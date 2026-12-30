#!/usr/bin/env python3
"""Extract every HTTP request the 2023-03-21 client can issue, from its call sites.

Why this exists
---------------
The route inventory in client-routes-2023.tsv was recovered by looking for route
*literals*. That misses anything that is not one: a verb picked at runtime (GET
for a small id batch, POST for a large one), a path assembled from pieces, a bare
base route whose arguments travel in the query. A literal also says nothing about
the parameters sent with it or the shape read back.

This works from the other end. Every request the client makes goes through a
handful of functions (the request constructor, and the wrappers around it), so it
finds every call to those and follows the registers back to the verb, host, path
and parameter names. A call site whose path cannot be resolved is reported, not
dropped, which is what makes the result a complete inventory rather than a sample.

    python tools/extract-client-contract.py \\
        C:/tmp/recroom-2023-03-21-isil/IsilDump \\
        DorkNet.Server.Tests/data/client-dto-keys-2023.json \\
        DorkNet.Server.Tests/data/client-contract-2023.json
"""

from __future__ import annotations

import collections
import json
import os
import re
import sys
from multiprocessing import Pool

VERBS = ["GET", "HEAD", "POST", "PUT", "DELETE", "PATCH", "MERGE"]

# BNDIAONDFFF..ctor(verb, host, path): the request builder every RecNet call uses.
REQUEST_CTOR = "0x1830036A0"
# Generic wrappers in NLDBPDCNNCF / CBKANFIOBCF, by argument layout.
WRAP_VERB_PATH = {"0x1835E53B0", "0x1835E5530", "0x181F32530", "0x1835E5230"}  # (this, verb, path)
WRAP_NAME_VERB_PATH = {"0x1835E50A0"}  # (this, operation name, verb, path)
# Their untyped siblings, which the dump calls by name: the first reads {success, error}
# although it returns a plain Task, the second looks at the status only.
UNTYPED_NAME_VERB_PATH = {"NLDBPDCNNCF.BDBHCEGKGDC": True, "NLDBPDCNNCF.FAIIKFJFCCD": False}
# BFDGEKKNAPB.PEFKBAEAOPD<T>, "ExpandRecNetResult": reads {Success, Error, Value}
# and hands on only Value, so the issuing method's own type hides the envelope.
EXPAND_VALUE = "0x181F26CC0"
# BNDIAONDFFF.AMMGOPHAAAC<T>, "SendWithNullableResponseAsync": 404 is a proper answer that
# means "there is none". With its first argument set, so is an empty body or "null".
# Every other request takes all three for a failure.
SEND_NULLABLE = "0x181F2E6B0"

# Named helpers: method suffix -> (verb argument or fixed verb, path argument,
# path prefix, answers with a RecNetResult).
HELPERS = {
    ".OBAGJBBIFGB": ("a0", 1, "account/me/", True),
    ".JNFEEDLCGHH": ("a1", 2, "", True),
    ".IBAKMFKEEDJ": ("a1", 2, "", False),
    "PAPLNIPKAMG.NKGALKBJBJG": (2, 1, "", False),
    "PAPLNIPKAMG.LDBMKNCNKGJ": (0, 1, "", False),
    "PAPLNIPKAMG.KDHHOCFACHB": (0, 0, "", False),
    "Matchmaking.HHJFFJEHLOB": (2, 0, "", False),
    "IKMMOCKDKAF.IOCFHCFLIMJ": (0, 0, "", False),
    "AHMBBJNANBP.HENNGEBFFJE": (3, 0, "api/roomkeys/v1/", False),
    "EEGNOHOELBG.BLHPIFIGADA": (2, 0, "api/relationships/", False),
    "OPMAPIOEIFG.HHAAAPKCLMN": (2, 1, "account/bulk/", False),
    "OPMAPIOEIFG.ILHILCFCNFF": (0, 1, "role/", False),
}
# The helpers above that call EXPAND_VALUE themselves.
EXPANDING_HELPERS = (".IBAKMFKEEDJ", "IKMMOCKDKAF.IOCFHCFLIMJ")
# What a helper appends to the path it was given.
HELPER_SUFFIX = {"ILHILCFCNFF": "/{1}"}
# Fields a helper names from its own argument, which only the caller knows.
HELPER_FIELD = {"HHAAAPKCLMN": 1}
# The bodies of those helpers forward their own arguments, so the request inside
# them is only meaningful at the caller.
FORWARDERS = {
    "OBAGJBBIFGB", "JNFEEDLCGHH", "IBAKMFKEEDJ", "HHJFFJEHLOB", "HENNGEBFFJE",
    "BLHPIFIGADA", "HHAAAPKCLMN", "ILHILCFCNFF", "ABNBIHKMNHM", "AFDDBCCJJMM",
    "NKGALKBJBJG", "LDBMKNCNKGJ", "KDHHOCFACHB", "LPGCECBKLKE", "LJICCHEFPMO",
    "EBDLHMKNGAK", "HEJAGBNBHFE", "HOAFABPOCPF", "CIBNPELNBEH", "OFCFIFEIGLE",
}
# Paths held in a static field, read from the declaring type's .cctor.
STATIC_PATHS = {
    ("EDHDJGFGGCJ", "EIMMHJNNMPL"): "api/gameconfigs/v1/all",
    ("OEGFNFEAAGO", "MJEJKIAELLN"): "api/inventions/v2/mine",
    ("AHMBBJNANBP", "IMDHLJFCCJB"): "api/roomkeys/v1/mine",
    ("LINKIECPDML", "EGEEFJHAGAM"): "api/incentivizedreferrals/referrals",
    # club/home/me, chosen on the same nullable club id the DELETE beside it uses.
    ("IKMMOCKDKAF", "JOPMBFIFFBB"): "club/home/me",
}

# Request parameters boxed as an enum. The client stringifies a boxed value with
# Object.ToString, so these travel as member NAMES ("Public"), never numbers. The
# dump has no member names; these come from the interop assemblies' metadata.
ENUM_NAMES = {
    "AKFCIMLMAKA": ["None", "RoomOwners", "All"],
    "APFAHOMCEHP": ["Public", "Private", "Dormroom", "Event", "Meetup", "Clubhouse", "MultiInstanceEvent"],
    "BAMLHAODDOG": ["Private", "Public", "Unlisted"],
    "BJBLPLKMLBE": ["Active", "Upcoming"],
    "DDIFIKACNBN": ["AllSubrooms", "OnlyEntrySubrooms"],
    "GJLKOMJKCFL": ["Private", "Public"],
    "HHJIBNMLOAC": ["Steam", "Oculus", "PlayStation", "Xbox", "RecNet", "IOS", "GooglePlay", "Standalone", "Pico"],
    "IFKEEPDDNBC": ["None", "Default", "First_Activity", "Game_Drop", "GameRewards", "LevelUp"],
    "JHAOFLCJNAL": ["Private", "Public", "Unlisted"],
    "JJDFPDDKLMO": ["Unassigned", "LimitedOneUseOnly", "DisallowKeyLock", "UseOnly", "EditAndSave", "Publish", "Charge", "Unlimited"],
    "LJGADMBNNMC": ["FirstActivityOfDay", "DailyChallengesComplete", "PostGameActivity", "PostQuestActivity",
                    "WeeklyCompleteButHaveSkin", "Levelup", "ReferralReward"],
    "LNJLEKOPAHB": ["Open", "InviteOnly", "AskToJoin"],
    "MJLECOMCJCN": ["MemberCount_Desc", "NewestFirst", "OldestFirst", "MostRecentlyUpdatedRoom", "MostRecentlyUpdatedInvention"],
    "MOFGOGFEHNN": ["Active", "Junior_Pending", "Moderation_Pending", "Moderation_Closed", "Moderation_Banned", "MarkedForDelete"],
    "PJBLEKMMACM": ["StartTime", "Attendance"],
}

# Bodies converted by a callback in a way the types alone do not show.
RESPONSES = {
    # GGJLNNPIHEG<FIAKMDGGIHH>: one board per club, which IOCFHCFLIMJ flattens.
    **dict.fromkeys(("announcements/mine", "announcements/subscription/mine"),
                    {"kind": "array", "type": "System.Collections.Generic.List`1<FIAKMDGGIHH>", "reader": "AECJMONHBHM"}),
    "eac/challenge": {"kind": "string", "type": "System.String"},
    # Writing one setting: the callback makes the returned object itself.
    "playersettings": {"kind": "any"},
}

# Enums read back as a bare JSON number.
NUMERIC_ENUMS = {"MGGNHLHPHOF", "GDIOEPIOPEE", "DLDNGEDFMOJ", "GMHDPPLGMDP/KLLFFIDADCN"}

MOVE = re.compile(r"^\t\d+ Move (\S+), (.*)$")
AWAITED = re.compile(r"^\t\d+ Move \S+, typeof\(FGLDKEJLAKB<(.*)>\)$")
CALL = re.compile(r'^\t\d+ Call(?:NoReturn)? ("[^"]*"|[^,]+)(?:, .*)?$')
CMOV = re.compile(r"cmov\w* (\w+),(\w+)")
SETCC = re.compile(r'"set\w+ (\w+)"')
ADD = re.compile(r"^\t\d+ Add (\w+), (\w+), (\d+)$")
READER = re.compile(r"^Method: (?!System\.Void )(\S.*?) \w+\(ref EILLEGCDDNJ \w+, KFGIIMCBFCL \w+\)", re.M)
RELEVANT = re.compile(
    r"BNDIAONDFFF|PAPLNIPKAMG|HTTPUrlEncodedForm|LPPEFJMCJFN|" +
    "|".join(WRAP_VERB_PATH | WRAP_NAME_VERB_PATH) + "|" +
    "|".join(k.split(".")[-1] for k in HELPERS))


def methods(text: str):
    """(first line number, signature, ISIL lines) for each method in a dump file."""
    current, body, in_isil = None, [], False
    for number, line in enumerate(text.split("\n"), 1):
        if line.startswith("Method: "):
            if current:
                yield (*current, body)
            current, body, in_isil = (number, line[8:]), [], False
        elif line.startswith("ISIL:"):
            in_isil = True
        elif in_isil and line:
            body.append((number, line))
    if current:
        yield (*current, body)


def show(value) -> str:
    if value is None:
        return "?"
    if isinstance(value, list):
        return "|".join(sorted({show(v) for v in value}))
    return str(value)


def unboxed(value) -> str:
    """A parameter's boxed type, or "" for a plain string. Values are left out on
    purpose: the client's literals include its own OAuth secrets."""
    text = show(value)
    return text[5:-1] if text.startswith("<box ") else ""


def trace(body):
    """Walk one method, tracking just enough register state to name arguments."""
    regs, calls, allocated, returned = {}, [], [], None

    def read(token: str):
        token = token.strip()
        if token in regs:
            return regs[token]
        if re.fullmatch(r"-?\d+", token):
            return int(token)
        if len(token) > 1 and token[0] == token[-1] == '"':
            return token[1:-1]
        return f"<{token}>"

    for number, line in body:
        if m := MOVE.match(line):
            regs[m[1]] = read(m[2])
            continue
        if m := CMOV.search(line):
            wide = lambda r: "r" + r[1:] if r[0] == "e" else re.sub("d$", "", r)
            a, b = wide(m[1]), wide(m[2])
            regs[a] = [regs.get(a), regs.get(b)]
            continue
        # A verb worked out from a comparison: "(value is not empty) + 3" is PUT or DELETE.
        if m := SETCC.search(line):
            regs[{"al": "rax", "bl": "rbx", "cl": "rcx", "dl": "rdx"}.get(m[1], "r" + m[1][:-1])] = [0, 1]
            continue
        if (m := ADD.match(line)) and m[1] == m[2] and regs.get(m[1]) == [0, 1]:
            regs[m[1]] = [int(m[3]), 1 + int(m[3])]
            continue
        if not (m := CALL.match(line)):
            continue
        name = m[1].strip('"')
        if name.startswith(("il2cpp_codegen_initialize", "il2cpp_runtime_class")):
            continue
        args = [regs.get(r) for r in ("rcx", "rdx", "r8", "r9")]
        result = f"<ret:{name}>"
        if name.startswith("il2cpp_codegen_object_new"):
            result = f"<new {args[0]}>"
            allocated.append(show(args[0]).removeprefix("<typeof(").removesuffix(")>"))
        elif name == "il2cpp_value_box":
            result = "<box " + show(args[0]).removeprefix("<typeof(").removesuffix(")>") + ">"
        elif name.startswith("String.Format"):
            result = show(args[0])
            for i, arg in enumerate(args[1:]):
                if isinstance(arg, str) and arg and not arg.startswith("<"):
                    result = result.replace("{%d}" % i, arg)
        elif name.startswith("String.Concat"):
            parts = [a for a in args[:3] if a not in (None, 0)]
            result = "".join("{x}" if show(p).startswith("<") else show(p) for p in parts)
        elif name.endswith(".JIECAFGCODK"):
            result = [0, 2]  # GET below the batch threshold, POST at or above it
        calls.append((number, name, args))
        returned = result
        for reg in ("rcx", "rdx", "r8", "r9", "r10", "r11", "rax"):
            regs.pop(reg, None)
        regs["rax"] = result
    return calls, allocated, returned


def request_of(name: str, args):
    """(verb value, path value, always a RecNetResult) when a call issues a request."""
    if name == REQUEST_CTOR:
        return args[1], args[3], False
    if name in WRAP_VERB_PATH:
        return args[1], args[2], False
    if name in WRAP_NAME_VERB_PATH or name in UNTYPED_NAME_VERB_PATH:
        return args[2], args[3], False
    if name.endswith("IKHNILFOBAD.Invoke"):
        return args[1], args[3], False
    for suffix, (verb, path, prefix, result) in HELPERS.items():
        if name.endswith(suffix):
            value = args[int(verb[1])] if isinstance(verb, str) else verb
            tail = HELPER_SUFFIX.get(suffix.split(".")[-1], "")
            return value, prefix + show(args[path]) + tail, result
    return None


def scan(job):
    root, path = job
    with open(path, encoding="utf8", errors="replace") as handle:
        text = handle.read()
    owner = os.path.relpath(path, root).replace("\\", "/").removesuffix(".txt")
    readers = [(m[1], owner) for m in READER.finditer(text)]
    if not RELEVANT.search(text):
        return [], {}, readers
    found, strings = [], {}
    for line, signature, body in methods(text):
        name = signature.split("(")[0].rsplit(" ", 1)[-1]
        calls, allocated, returned = trace(body)
        if signature.startswith("System.String ") and isinstance(returned, str):
            strings[f"{owner.split('/')[-1]}.{name}"] = returned
        requests, params, raw_json, files, result, helpers, nothing = [], [], False, False, False, [], []
        expands = any(callee == EXPAND_VALUE or callee.endswith(EXPANDING_HELPERS) for _, callee, _ in calls)
        for number, callee, args in calls:
            # An overload that takes no path shares its name with one that does.
            if (req := request_of(callee, args)) and show(req[1]) != "0":
                verbs = req[0] if isinstance(req[0], list) else [req[0]]
                requests.append((number, expands or callee in WRAP_NAME_VERB_PATH or UNTYPED_NAME_VERB_PATH.get(callee, False), [VERBS[v] if isinstance(v, int) and 0 <= v < 7 else "?" for v in verbs], show(req[1])))
                result |= req[2]
            if callee.startswith("BNDIAONDFFF") and callee.endswith(".AFGEDDANEKP") or callee.endswith(".AddField") or callee == "LPPEFJMCJFN.HPPLDPNMEIL":
                key = show(args[1])
                if not key.startswith("<"):
                    params.append({"name": key, "type": unboxed(args[2]), "list": "<>" in callee})
            elif (callee.startswith("0x") or callee.endswith((".LEKDNNLMAOC", ".PMPHCMKNBHE"))) and callee != REQUEST_CTOR:
                # Generic instances have no name in the dump. The ones that take a
                # bare identifier second are the list overloads of the field adder,
                # and Dictionary.Add where the fields are collected first.
                if isinstance(args[1], str) and re.fullmatch(r"[A-Za-z]\w+", args[1]):
                    params.append({"name": args[1], "type": "", "list": True})
            helper = callee.split(".")[-1]
            if helper in FORWARDERS:
                helpers.append(helper)
                if helper in HELPER_FIELD:
                    params.append({"name": show(args[HELPER_FIELD[helper]]), "type": "", "list": True})
            if callee == SEND_NULLABLE:
                nothing = ["404", "blank"] if args[1] == 1 else ["404"]
            raw_json |= callee == "BNDIAONDFFF.FJLLPHFOOJJ"
            files |= callee == "BNDIAONDFFF.BPHHLAIILHP"
            result |= callee.endswith(".PEFKBAEAOPD")
        if name in FORWARDERS:
            requests = []
        if name in FORWARDERS or requests or ((params or raw_json or files) and "BNDIAONDFFF" in signature):
            found.append(dict(owner=owner, line=line, name=name, signature=signature, requests=requests,
                              params=params, json=raw_json, file=files, result=result, allocated=allocated, helpers=helpers,
                              quiet=read_quietly(signature, body), nothing=nothing))
    return found, strings, readers


def read_quietly(signature: str, body) -> str | None:
    """What a method reads although it hands on only that it is done.

    Its signature says LDGADANDBIO, a promise of nothing, but it waits for a
    promise of something: an empty answer is an error to that one."""
    if not signature.startswith("LDGADANDBIO "):
        return None
    awaited = {m[1] for _, line in body if (m := AWAITED.match(line))} - {"AAPIOIOAJKM"}
    return awaited.pop() if len(awaited) == 1 else None


def generic_args(text: str) -> list[str]:
    """Top-level type arguments of a generic type name."""
    depth, start, out = 0, text.index("<") + 1, []
    for i, char in enumerate(text):
        if char == "<":
            depth += 1
        elif char == ">":
            depth -= 1
        if (char == "," and depth == 1) or (char == ">" and depth == 0):
            out.append(text[start:i].strip())
            start = i + 1
    return out


def short(name: str) -> str:
    """The dump spells the same type with and without its namespace or outer type."""
    return re.sub(r"(?:\w+[./])+(?=\w)", "", name)


def response_of(signature: str, is_result: bool, allocated, readers, keys):
    """What the issuing method deserialises the body into.

    That is usually its own return type. When the method converts the body first,
    it allocates a Func<Wire, Returned>, and Wire is what travels."""
    declared = signature.split("(")[0].rsplit(" ", 1)[0]
    if is_result:
        return {"kind": "result"}
    if m := re.fullmatch(r"(?:System\.Threading\.Tasks\.Task`1|FGLDKEJLAKB)<(.*)>", declared):
        declared = m[1]
    else:
        return {"kind": "any"}
    wires = []
    for name in allocated:
        if name.startswith("System.Func`2<"):
            wire, returned = generic_args(name)
            # A Tuple is two requests awaited together, each with its own type.
            if short(returned) in (short(declared), f"FGLDKEJLAKB<{short(declared)}>") \
                    and wire != "AAPIOIOAJKM" and "Tuple`" not in wire:
                wires.append(wire)
    if len(set(wires)) > 1:
        wires = [w for w in wires if w != "String"]  # the error callback's message
    if len(set(wires)) == 1:
        declared = wires[0]
    elif declared == "System.Boolean" and "System.Func`1<Boolean>" in allocated:
        # Resolves to a constant once the call succeeds. Any body that is read goes
        # to a separate handler; without one the body is ignored.
        handled = {generic_args(a)[0] for a in allocated if a.startswith("System.Action`1<")} - {"String"}
        if len(handled) != 1:
            return {"kind": "any"}
        declared = handled.pop()
    if declared == "DJMHAFPGLLN":
        return {"kind": "result"}
    declared = re.sub(r"^(?:System\.)?Nullable`1<(.*)>$", r"\1", declared)
    if declared in NUMERIC_ENUMS:
        return {"kind": "number", "type": declared}
    scalars = {"Int32": "number", "Int64": "number", "UInt32": "number", "Byte": "number",
               "Boolean": "boolean", "String": "string", "Guid": "string", "DateTime": "string"}
    if short(declared) in scalars:
        return {"kind": scalars[short(declared)], "type": declared}
    element = declared
    kind = "object"
    if m := re.fullmatch(r"(?:System\.Collections\.Generic\.)?(?:List|IList|IReadOnlyList|HashSet)`1<(.*)>", declared):
        kind, element = "array", m[1]
    elif re.match(r"(?:System\.Collections\.Generic\.)?Dictionary", declared):
        kind = "object"
    elif declared == "AAPIOIOAJKM" or short(declared).startswith("Byte["):
        return {"kind": "any"}
    out = {"kind": kind, "type": declared}
    for reader in readers.get(element, []):
        if (name := reader.split("/")[-1]) in keys:
            out["reader"] = name
    return out


def main(dump: str, keys_path: str, out_path: str) -> None:
    root = os.path.join(dump, "RecNet.Runtime")
    files = [os.path.join(d, f) for d, _, names in os.walk(root) if "BestHTTP" not in d for f in names]
    # The one RecNet request issued outside the RecNet assembly: the boot signature fetch.
    extra = os.path.join(dump, "Assembly-CSharp")
    files += [os.path.join(extra, "JFDPIJFDHAD.txt")]
    with Pool() as pool:
        scanned = pool.map(scan, [(root if f.startswith(root) else extra, f) for f in files], chunksize=20)
    with open(keys_path, encoding="utf8") as handle:
        keys = json.load(handle)

    found = [m for ms, _, _ in scanned for m in ms]
    strings = {k: v for _, ss, _ in scanned for k, v in ss.items()}
    readers = collections.defaultdict(list)
    for _, _, rs in scanned:
        for dto, reader in rs:
            readers[dto].append(reader)
    # Parameters are often added by a callback the call site allocates a closure for.
    closures = collections.defaultdict(list)
    forwarded = {}
    for m in found:
        if m["name"] in FORWARDERS:
            forwarded[m["name"]] = m
        elif not m["requests"]:
            closures[m["owner"].split("/")[-1]].append(m)

    contract, unresolved = [], []
    for m in found:
        params, raw_json, file = list(m["params"]), m["json"], m["file"]
        for helper in m["helpers"]:
            if helper in forwarded:
                params += forwarded[helper]["params"]
        for allocated in set(m["allocated"]):
            nested = re.sub(r"[<>]", "_", "_NestedType_".join(re.split(r"[./]", allocated.removeprefix("RecNet."))))
            for closure in closures.get(nested, []):
                params += closure["params"]
                raw_json |= closure["json"]
                file |= closure["file"]
        for number, enveloped, verbs, path in m["requests"]:
            if r := re.fullmatch(r"<ret:(.*)>", path):
                path = strings.get(r[1], path)
            path = STATIC_PATHS.get((m["owner"], m["name"]), path)
            path = re.sub(r"<[^>]*>+", "{x}", path) if not path.startswith("<") else path
            source = f"{m['owner']}.txt:{number}"
            if path.startswith("<") or "?" in verbs:
                unresolved.append(f"{source} {verbs} {path} {m['signature'][:100]}")
                continue
            unique = {}
            for p in params:
                if p["type"] or p["name"] not in {name for name, _ in unique}:
                    unique[(p["name"], p["type"])] = p
            for p in unique.values():
                enum = re.sub(r"^System\.Nullable`1<(.*)>$", r"\1", p["type"]).split(".")[-1]
                if enum in ENUM_NAMES:
                    p["enum"] = ENUM_NAMES[enum]
            signature = m["signature"]
            if m["quiet"]:
                quiet = m["quiet"]
                if short(quiet).startswith(("IPCJLCNIBEG`1<", "IPCJLCNIBEG<", "AECMPGPHAII<", "AECMPGPHAII`1<")):
                    enveloped, quiet = True, generic_args(quiet)[0]
                signature = f"FGLDKEJLAKB<{quiet}> quiet()"
            response = dict(RESPONSES.get(path, {})) or response_of(signature, m["result"], m["allocated"], readers, keys)
            if enveloped:
                response["envelope"] = True  # {success, value, error} around the declared type
            if m["nothing"]:
                response["nothing"] = m["nothing"]  # what stands for "there is none"
            contract.append({
                "verbs": sorted(set(verbs)), "path": path.strip("/"), "source": source,
                "params": list(unique.values()),
                "body": "json" if raw_json else "file" if file else "form",
                "response": response,
            })
    contract.sort(key=lambda c: (c["path"].lower(), c["verbs"], c["source"]))
    with open(out_path, "w", encoding="utf8", newline="\n") as handle:
        handle.write("[\n" + ",\n".join(json.dumps(c) for c in contract) + "\n]\n")
    print(f"{len(contract)} requests -> {out_path}")
    print(f"{len(unresolved)} unresolved")
    for line in unresolved:
        print("  " + line)


if __name__ == "__main__":
    if len(sys.argv) != 4:
        sys.exit(__doc__)
    main(*sys.argv[1:])
