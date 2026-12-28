// Right colours on headsets whose OpenXR runtime only has sRGB pictures.
//
// The client asks for plain RGBA8 eye pictures and writes finished
// (gamma-encoded) colours into them. A runtime without that format, such as
// the Steam Frame's, gets an sRGB one from the conversion's OpenXR adapter
// instead, and OpenGL then encodes every colour a second time: the game looks
// washed out. So the game is given a plain RGBA8 view of each picture. It is
// the same memory, written as the client means it, and the runtime still reads
// it as sRGB.
//
// Only a build converted to OpenXR has these calls; on a Quest nothing here
// finds anything to do.

#include <dlfcn.h>
#include <elf.h>
#include <link.h>
#include <pthread.h>
#include <stdint.h>
#include <string.h>
#include <sys/mman.h>
#include <unistd.h>

#include "eye_colors.h"

extern "C" int __android_log_print(int prio, const char *tag, const char *fmt, ...);
#define LOGI(...) __android_log_print(4, "DORKNET", __VA_ARGS__)
#define LOGE(...) __android_log_print(6, "DORKNET", __VA_ARGS__)

// -------------------------------------------------- the bits of OpenXR used --

typedef int32_t XrResult;   // 0 = success, negative = failure
typedef uint64_t XrHandle;
typedef void (*XrFn)();

struct XrSwapchainCreateInfo {
    uint32_t type;
    const void *next;
    uint64_t create_flags, usage_flags;
    int64_t format;
    uint32_t samples, width, height, faces, layers, mips;
};

struct XrSwapchainImageGles {
    uint32_t type;
    void *next;
    uint32_t image;
};

static constexpr uint32_t kSwapchainImageGles = 1000024002;

// ------------------------------------------------------------------ OpenGL --

static constexpr uint32_t kRgba8 = 0x8058, kTexture2D = 0x0DE1, kTexture2DArray = 0x8C1A;

typedef uint32_t (*GlGetError)();
typedef void (*GlGenTextures)(int32_t n, uint32_t *ids);
typedef void (*GlDeleteTextures)(int32_t n, const uint32_t *ids);
typedef void (*GlTextureView)(uint32_t view, uint32_t target, uint32_t of, uint32_t format,
                              uint32_t first_level, uint32_t levels, uint32_t first_layer, uint32_t layers);

static void *gl(const char *name) {
    typedef void *(*Get)(const char *);
    static const Get get = [] {
        void *egl = dlopen("libEGL.so", RTLD_NOW);
        return egl ? (Get)dlsym(egl, "eglGetProcAddress") : nullptr;
    }();
    return get ? get(name) : nullptr;
}

// -------------------------------------------------------------- swapchains --

struct Swapchain {
    XrHandle handle;
    uint32_t width, height, layers, mips;
    uint32_t count, real[8], view[8];
};

static Swapchain g_swapchains[32];
static pthread_mutex_t g_lock = PTHREAD_MUTEX_INITIALIZER;

static Swapchain *find_swapchain(XrHandle handle) {
    for (Swapchain &s : g_swapchains)
        if (s.handle == handle) return &s;
    return nullptr;
}

static uint32_t plain_view(const Swapchain &s, uint32_t image) {
    static const auto view_of = [] {
        void *f = gl("glTextureViewOES");
        return (GlTextureView)(f ? f : gl("glTextureViewEXT"));
    }();
    static const auto gen = (GlGenTextures)gl("glGenTextures");
    static const auto del = (GlDeleteTextures)gl("glDeleteTextures");
    static const auto error = (GlGetError)gl("glGetError");
    if (!view_of || !gen || !del || !error) return 0;
    while (error()) {}
    uint32_t view = 0;
    gen(1, &view);
    view_of(view, s.layers > 1 ? kTexture2DArray : kTexture2D, image, kRgba8, 0, s.mips, 0, s.layers);
    uint32_t e = error();
    if (e == 0) return view;
    LOGE("eye colours: no plain view of picture %u (GL error 0x%x); colours stay too bright", image, e);
    del(1, &view);
    return 0;
}

static XrResult (*orig_create)(XrHandle session, const XrSwapchainCreateInfo *info, XrHandle *out);
static XrResult hk_create(XrHandle session, const XrSwapchainCreateInfo *info, XrHandle *out) {
    XrResult r = orig_create(session, info, out);
    if (r < 0 || !info || !out || info->format != kRgba8 || info->faces != 1) return r;
    pthread_mutex_lock(&g_lock);
    if (Swapchain *s = find_swapchain(0))
        *s = { *out, info->width, info->height, info->layers, info->mips, 0, {}, {} };
    pthread_mutex_unlock(&g_lock);
    return r;
}

static XrResult (*orig_destroy)(XrHandle swapchain);
static XrResult hk_destroy(XrHandle swapchain) {
    pthread_mutex_lock(&g_lock);
    if (Swapchain *s = swapchain ? find_swapchain(swapchain) : nullptr) {
        auto del = (GlDeleteTextures)gl("glDeleteTextures");
        for (uint32_t i = 0; del && i < s->count; i++)
            if (s->view[i]) del(1, &s->view[i]);
        *s = {};
    }
    pthread_mutex_unlock(&g_lock);
    return orig_destroy(swapchain);
}

static XrResult (*orig_images)(XrHandle swapchain, uint32_t capacity, uint32_t *count, XrSwapchainImageGles *images);
static XrResult hk_images(XrHandle swapchain, uint32_t capacity, uint32_t *count, XrSwapchainImageGles *images) {
    XrResult r = orig_images(swapchain, capacity, count, images);
    if (r < 0 || !capacity || !count || !images || images[0].type != kSwapchainImageGles) return r;
    pthread_mutex_lock(&g_lock);
    if (Swapchain *s = swapchain ? find_swapchain(swapchain) : nullptr) {
        if (!s->count && *count <= 8) {
            for (uint32_t i = 0; i < *count; i++) {
                s->real[i] = images[i].image;
                s->view[i] = plain_view(*s, images[i].image);
            }
            s->count = *count;
            LOGI("eye colours: %ux%ux%u, %u pictures, plain view %s", s->width, s->height, s->layers,
                 s->count, s->view[0] ? "in use" : "refused");
        }
        for (uint32_t i = 0; i < s->count && i < *count; i++)
            if (s->view[i]) images[i].image = s->view[i];
    }
    pthread_mutex_unlock(&g_lock);
    return r;
}

#ifdef DN_EYE_DUMP
#include "eye_dump.inc"
#endif

// ----------------------------------------------------------------- arming ---

static XrResult (*orig_get_proc)(XrHandle instance, const char *name, XrFn *out);
static XrResult hk_get_proc(XrHandle instance, const char *name, XrFn *out) {
    XrResult r = orig_get_proc(instance, name, out);
    if (r < 0 || !name || !out || !*out) return r;
#define DN_XR(xr_name, stem)                              \
    if (strcmp(name, xr_name) == 0) {                     \
        orig_##stem = (decltype(orig_##stem))*out;        \
        *out = (XrFn)hk_##stem;                           \
    }
    DN_XR("xrCreateSwapchain", create)
    DN_XR("xrDestroySwapchain", destroy)
    DN_XR("xrEnumerateSwapchainImages", images)
#ifdef DN_EYE_DUMP
    DN_XR("xrAcquireSwapchainImage", acquire)
    DN_XR("xrReleaseSwapchainImage", release)
#endif
#undef DN_XR
    return r;
}

// Meta's plugin looks most functions up through a second handle on the loader.
static void *hk_ovrplugin_dlsym(void *lib, const char *name) {
    void *real = dlsym(lib, name);
    if (!real || !name || strcmp(name, "xrGetInstanceProcAddr") != 0) return real;
    orig_get_proc = (decltype(orig_get_proc))real;
    return (void *)hk_get_proc;
}

void **dn_import_slot(uintptr_t base, const char *import) {
    const auto *eh = (const Elf64_Ehdr *)base;
    const auto *ph = (const Elf64_Phdr *)(base + eh->e_phoff);
    const Elf64_Dyn *dyn = nullptr;
    for (int i = 0; i < eh->e_phnum; i++)
        if (ph[i].p_type == PT_DYNAMIC) dyn = (const Elf64_Dyn *)(base + ph[i].p_vaddr);
    if (!dyn) return nullptr;
    const Elf64_Sym *symbols = nullptr;
    const char *names = nullptr;
    const Elf64_Rela *slots = nullptr;
    size_t bytes = 0;
    for (; dyn->d_tag != DT_NULL; dyn++) {
        if (dyn->d_tag == DT_SYMTAB) symbols = (const Elf64_Sym *)(base + dyn->d_un.d_ptr);
        if (dyn->d_tag == DT_STRTAB) names = (const char *)(base + dyn->d_un.d_ptr);
        if (dyn->d_tag == DT_JMPREL) slots = (const Elf64_Rela *)(base + dyn->d_un.d_ptr);
        if (dyn->d_tag == DT_PLTRELSZ) bytes = dyn->d_un.d_val;
    }
    if (!symbols || !names || !slots) return nullptr;
    for (size_t i = 0; i < bytes / sizeof(Elf64_Rela); i++)
        if (ELF64_R_TYPE(slots[i].r_info) == R_AARCH64_JUMP_SLOT &&
            strcmp(names + symbols[ELF64_R_SYM(slots[i].r_info)].st_name, import) == 0)
            return (void **)(base + slots[i].r_offset);
    return nullptr;
}

bool dn_replace_import(void **slot, void *hook) {
    uintptr_t page = (uintptr_t)slot & ~((uintptr_t)getpagesize() - 1);
    if (mprotect((void *)page, getpagesize(), PROT_READ | PROT_WRITE) != 0) return false;
    __atomic_store_n(slot, hook, __ATOMIC_RELEASE);
    return true;
}

// Runs under the linker's lock, so a library it finds is completely loaded.
static int find_ovrplugin(dl_phdr_info *info, size_t, void *out) {
    if (!info->dlpi_name || !strstr(info->dlpi_name, "libOVRPlugin.so")) return 0;
    *(uintptr_t *)out = info->dlpi_addr;
    return 1;
}

static void *wait_for_ovrplugin(void *) {
    uintptr_t base = 0;
    for (int i = 0; i < 30000 && !base; i++) {
        dl_iterate_phdr(find_ovrplugin, &base);
        if (!base) usleep(2000);
    }
    if (!base) return nullptr;
    void **slot = dn_import_slot(base, "xrGetInstanceProcAddr");
    if (!slot) return nullptr;   // Meta's own library for the Quest: no OpenXR
    orig_get_proc = (decltype(orig_get_proc))*slot;
    void **lookup = dn_import_slot(base, "dlsym");
    if (dn_replace_import(slot, (void *)hk_get_proc) &&
        (!lookup || dn_replace_import(lookup, (void *)hk_ovrplugin_dlsym)))
        LOGI("eye colours: watching OpenXR pictures");
    else
        LOGE("eye colours: can't change libOVRPlugin.so's imports");
    return nullptr;
}

void dn_arm_eye_colors() {
    pthread_t t;
    if (pthread_create(&t, nullptr, wait_for_ovrplugin, nullptr) == 0) pthread_detach(t);
}
