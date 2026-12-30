using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using System.Text.Json.Serialization;
using DorkNet.Server.Auth;
using DorkNet.Server.Binding;
using DorkNet.Server.Controllers.API.Avatar.V4;
using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;
using DorkNet.Server.Services;

namespace DorkNet.Server.Controllers.API.CustomAvatarItems;

[ApiController]
[Route("api/customAvatarItems")]
[Route("api/customAvatarItems/v1")]
[Route("api/customAvatarItems/v2")]
public class CustomAvatarItemsController(
    DorkNetDbContext db,
    LevelService level,
    IObjectStorage storage,
    ILogger<CustomAvatarItemsController> logger) : ControllerBase
{
    /// <summary>Floor price for a publicly listed custom item. The client
    /// asks for this over the wire (<c>api/customAvatarItems/v1/minPriceForPublicItem</c>,
    /// RecNet.Runtime/MPBLNLMCEDL.txt:6893) and then enforces it locally in the
    /// designer, so the number the create/update paths clamp to and the number
    /// served on that route have to be the same constant or the client's own
    /// validation disagrees with the server's rejection.</summary>
    private const int MinPublicItemPrice = 100;

    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] string? q = null,
        [FromQuery] string? query = null,
        [FromQuery] int skip = 0,
        [FromQuery] int take = 50)
    {
        take = Math.Clamp(take, 1, 100);
        skip = Math.Max(0, skip);
        var needle = (q ?? query ?? string.Empty).Trim().ToLowerInvariant();
        IQueryable<CustomAvatarItemEntity> rows = db.CustomAvatarItems
            .Where(i => i.IsPublic);
        if (needle.Length > 0)
        {
            rows = rows.Where(i =>
                i.Name.ToLower().Contains(needle) ||
                i.Description.ToLower().Contains(needle));
        }

        var result = await rows
            .OrderByDescending(i => i.UpdatedAt)
            .Skip(skip)
            .Take(take)
            .ToListAsync();
        return Ok(result.Select(ToWire));
    }

    /// <summary>POST api/customAvatarItems/v1 — publish a shirt from the
    /// in-game designer. The collection route was GET-only, so every
    /// create 405'd and the designer's "publish" button could never work.
    ///
    /// The 2023-03-21 client sends <c>multipart/form-data</c> (verb ordinal
    /// rdx=2=POST at RecNet.Runtime/MPBLNLMCEDL.txt:1352-1354): a named
    /// param <c>"metadata"</c> carrying JsonConvert.SerializeObject of the
    /// DCKDCBDHDKI request object, then TWO file parts, <c>"thumbnailImage"</c>
    /// and <c>"design"</c>, both with filename <c>"file.bin"</c>
    /// (:1362-1390). The metadata keys are those DCKDCBDHDKI's generated
    /// formatter writes (ILJOBJDPBNJ), see <see cref="DesignRequest"/>.</summary>
    [HttpPost]
    [Authorize]
    [Consumes("multipart/form-data", "application/x-www-form-urlencoded", "application/json")]
    [RecNetEnvelope(Noun = "item")]
    public async Task<IActionResult> Create()
    {
        var pid = this.RequireCurrentPlayerId();
        var req = await ReadDesignRequestAsync();

        var name = (req.Name ?? string.Empty).Trim();
        if (name.Length < 3) return BadRequest(new { error = "name_too_short" });
        if (name.Length > 128) name = name[..128];
        var description = (req.Description ?? string.Empty).Trim();
        if (description.Length > 1024) description = description[..1024];

        var item = new CustomAvatarItemEntity
        {
            CreatorPlayerId = pid,
            Name = name,
            Description = description,
            Price = Math.Max(MinPublicItemPrice, req.Price ?? MinPublicItemPrice),
            BaseAvatarItemId = TemplateId(req.BaseAvatarItemId),
            Color = Trim(req.BaseAvatarItemColor, 64),
        };
        SetAccessibility(item, req.Accessibility ?? WireAccessibility.Private);

        // "thumbnailImage" → ImageName (card art), "design" → AssetName (the
        // shirt texture itself). Fall back to positional order for any client
        // that names the parts differently.
        var (thumbnail, asset) = ReadItemFileParts();
        if (thumbnail is not null)
            item.ImageName = await StoreImageBlobAsync(pid, thumbnail, "custom item thumbnail");
        if (asset is not null)
            item.AssetName = await StoreImageBlobAsync(pid, asset, "custom item design");

        db.CustomAvatarItems.Add(item);
        await db.SaveChangesAsync();
        await EnsureOwnershipAsync(pid, item.Id);

        logger.LogInformation(
            "[customAvatarItems] created {PublicId} by {Pid} name='{Name}' image={Image} asset={Asset}",
            item.PublicId, pid, item.Name, item.ImageName, item.AssetName);
        return Ok(ToWire(item));
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id)
    {
        var item = await db.CustomAvatarItems.FirstOrDefaultAsync(i => i.PublicId == id);
        if (item is null) return NotFound();
        if (item.ItemType == (int)WireAccessibility.Private && !item.IsPublic
            && item.CreatorPlayerId != this.CurrentPlayerId()) return Forbid();
        return Ok(ToWire(item));
    }

    /// <summary>PUT api/customAvatarItems/v1/{id} — edit an item. Raw JSON
    /// body (MPBLNLMCEDL.txt:1913) with Name, Description, Price and
    /// Accessibility; an absent member leaves the stored value alone. The
    /// answer is parsed as <c>{Success, Error}</c>, after which the client
    /// refetches the item itself, so returning the item here read as a failed
    /// save.</summary>
    [HttpPut("{id:guid}")]
    [Authorize]
    public async Task<IActionResult> Update(Guid id)
    {
        var pid = this.RequireCurrentPlayerId();
        var item = await db.CustomAvatarItems.FirstOrDefaultAsync(i => i.PublicId == id);
        if (item is null) return NotFound();
        if (item.CreatorPlayerId != pid) return Forbid();

        var req = await ReadDesignRequestAsync();
        if (req.Name is { } rawName)
        {
            var name = rawName.Trim();
            if (name.Length < 3) return BadRequest(new { error = "name_too_short" });
            item.Name = name.Length > 128 ? name[..128] : name;
        }
        if (req.Description is { } rawDescription)
        {
            var description = rawDescription.Trim();
            item.Description = description.Length > 1024 ? description[..1024] : description;
        }
        if (req.Price is { } price) item.Price = Math.Max(MinPublicItemPrice, price);
        if (req.Accessibility is { } accessibility) SetAccessibility(item, accessibility);
        item.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();
        return RecNetResults.Ok();
    }

    /// <summary>DELETE api/customAvatarItems/v1/{id} — verb ordinal 4 on the
    /// same String.Format("{0}/v1/{1}") URL
    /// (RecNet.Runtime/MPBLNLMCEDL.txt:2188-2199), answered with
    /// <c>{Success, Error}</c>.
    ///
    /// <see cref="CustomAvatarItemEntity"/> has no IsDeleted column (unlike
    /// UgcPurchasableEntity), and adding one is a schema migration, so this
    /// is a real delete: the ownership rows go first so nobody keeps the
    /// item in their wardrobe, then the item row itself.</summary>
    [HttpDelete("{id:guid}")]
    [Authorize]
    public async Task<IActionResult> Delete(Guid id)
    {
        var pid = this.RequireCurrentPlayerId();
        var item = await db.CustomAvatarItems.FirstOrDefaultAsync(i => i.PublicId == id);
        if (item is null) return RecNetResults.Ok();
        if (item.CreatorPlayerId != pid) return Forbid();

        var ownership = await db.CustomAvatarItemOwnership
            .Where(o => o.CustomAvatarItemId == item.Id)
            .ToListAsync();
        if (ownership.Count > 0) db.CustomAvatarItemOwnership.RemoveRange(ownership);
        db.CustomAvatarItems.Remove(item);
        await db.SaveChangesAsync();
        logger.LogInformation(
            "[customAvatarItems] deleted {PublicId} by {Pid} ({Owners} ownership rows removed)",
            id, pid, ownership.Count);
        return RecNetResults.Ok();
    }

    /// <summary>GET/POST api/customAvatarItems/v1/bulk — resolve the custom
    /// items other players are wearing. The guid-list parameter key the
    /// client uses is the literal <c>"customAvatarItemIds"</c>
    /// (RecNet.Runtime/MPBLNLMCEDL_NestedType_KKEBBAAGHAM.txt:232-244, POST
    /// ordinal rdx=2), which no read path here honoured, and the old
    /// <c>[FromBody] BulkRequest</c> parameter made ASP.NET reject a
    /// form-urlencoded body with 415 before the handler ran. Result: an
    /// empty array, remote players' shirts never rendered, and the client
    /// re-queried the same ids forever — the same failure the ugcPurchasables
    /// bulk endpoint hit. The binding is gone; <see cref="ReadIdsAsync"/>
    /// now reads the key from the JSON body, the form and the query.
    ///
    /// Not filtered by accessibility: a private shirt its creator is wearing
    /// still has to render for everyone in the room, and the guid only
    /// reaches a client through an outfit or a listing.</summary>
    [HttpGet("bulk")]
    [HttpPost("bulk")]
    public async Task<IActionResult> Bulk()
    {
        var ids = await ReadIdsAsync();
        if (ids.Count == 0) return Ok(Array.Empty<object>());
        var rows = await db.CustomAvatarItems
            .Where(i => ids.Contains(i.PublicId))
            .ToListAsync();
        return Ok(rows.Select(ToWire));
    }

    [HttpGet("featured")]
    public async Task<IActionResult> Featured([FromQuery] int take = 50)
    {
        take = Math.Clamp(take, 1, 100);
        var rows = await db.CustomAvatarItems
            .Where(i => i.IsPublic && i.IsFeatured)
            .OrderByDescending(i => i.UpdatedAt)
            .Take(take)
            .ToListAsync();
        return Ok(rows.Select(ToWire));
    }

    [HttpGet("hot")]
    public async Task<IActionResult> Hot([FromQuery] int take = 50)
    {
        take = Math.Clamp(take, 1, 100);
        var rows = await db.CustomAvatarItems
            .Where(i => i.IsPublic)
            .OrderByDescending(i => i.CheerCount)
            .ThenByDescending(i => i.PurchaseCount)
            .ThenByDescending(i => i.UpdatedAt)
            .Take(take)
            .ToListAsync();
        return Ok(rows.Select(ToWire));
    }

    [HttpGet("new")]
    public async Task<IActionResult> New([FromQuery] int take = 50)
    {
        take = Math.Clamp(take, 1, 100);
        var rows = await db.CustomAvatarItems
            .Where(i => i.IsPublic)
            .OrderByDescending(i => i.CreatedAt)
            .Take(take)
            .ToListAsync();
        return Ok(rows.Select(ToWire));
    }

    [HttpGet("fromCreator/{creatorId:long}")]
    public async Task<IActionResult> FromCreator(
        long creatorId,
        [FromQuery] int skip = 0,
        [FromQuery] int take = 100)
    {
        skip = Math.Max(0, skip);
        take = Math.Clamp(take, 1, 100);
        var currentPlayerId = this.CurrentPlayerId();
        var query = db.CustomAvatarItems
            .Where(i => i.CreatorPlayerId == creatorId
                        && (i.IsPublic || i.CreatorPlayerId == currentPlayerId));
        var total = await query.CountAsync();
        var rows = await query
            .OrderByDescending(i => i.UpdatedAt)
            .Skip(skip)
            .Take(take)
            .ToListAsync();
        // Paged container, not a bare array — the client deserializes this into
        // CKFLFJCNEPH {Results, TotalResults}, same as Owned() below.
        return Ok(new { Results = rows.Select(ToWire), TotalResults = total });
    }

    [HttpGet("me")]
    [Authorize]
    public async Task<IActionResult> Me([FromQuery] int skip = 0, [FromQuery] int take = 100)
    {
        var pid = this.RequireCurrentPlayerId();
        skip = Math.Max(0, skip);
        take = Math.Clamp(take, 1, 100);

        var createdQuery = db.CustomAvatarItems
            .Where(i => i.CreatorPlayerId == pid)
            .OrderByDescending(i => i.UpdatedAt);
        var total = await createdQuery.CountAsync();
        var created = await createdQuery
            .Skip(skip)
            .Take(take)
            .ToListAsync();
        var ownedIds = await db.CustomAvatarItemOwnership
            .Where(o => o.PlayerId == pid)
            .Select(o => o.CustomAvatarItemId)
            .ToListAsync();
        var owned = ownedIds.Count == 0
            ? new List<CustomAvatarItemEntity>()
            : await db.CustomAvatarItems
                .Where(i => ownedIds.Contains(i.Id))
                .OrderByDescending(i => i.UpdatedAt)
                .ToListAsync();

        return Ok(new
        {
            Results = created.Select(ToWire),
            TotalResults = total,
            Created = created.Select(ToWire),
            Owned = owned.Select(ToWire),
        });
    }

    [HttpGet("owned")]
    [Authorize]
    public async Task<IActionResult> Owned([FromQuery] int skip = 0, [FromQuery] int take = 100)
    {
        var pid = this.RequireCurrentPlayerId();
        skip = Math.Max(0, skip);
        take = Math.Clamp(take, 1, 100);

        var query = db.CustomAvatarItemOwnership
            .Where(o => o.PlayerId == pid)
            .Join(db.CustomAvatarItems, o => o.CustomAvatarItemId, i => i.Id, (o, i) => i)
            .OrderByDescending(i => i.UpdatedAt);
        var total = await query.CountAsync();
        var rows = await query
            .Skip(skip)
            .Take(take)
            .ToListAsync();
        return Ok(new
        {
            Results = rows.Select(ToWire),
            TotalResults = total,
        });
    }

    [HttpGet("isCreationAllowedForAccount")]
    [Authorize]
    public async Task<IActionResult> IsCreationAllowedForAccount()
    {
        var pid = this.RequireCurrentPlayerId();
        var player = await db.Players
            .Where(p => p.Id == pid)
            .Select(p => new { p.IsJunior, p.BannedUntil })
            .FirstOrDefaultAsync();
        var allowed = player is not null
            && !player.IsJunior
            && (player.BannedUntil is null || player.BannedUntil <= DateTime.UtcNow);
        // NOT a bare boolean, unlike the two sibling gates below. The issuing
        // method GGMDLMLJDDK (RecNet.Runtime/MPBLNLMCEDL.txt:6048, route on
        // :6205) parses the body as DJMHAFPGLLN — {Boolean @0x10, String} —
        // (generic token 0x188477F70 at :6216; Func<DJMHAFPGLLN,…> at :6223)
        // and its success continuation HONEEPBHNLB reads the bool at +0x10
        // (:9155-9216).
        // DJMHAFPGLLN's converter LMCCNLLHLCJ registers exactly the keys
        // "Success" and "Error" (LMCCNLLHLCJ.txt:191-254). A bare `true`
        // failed that parse, so the client logged "Failed to query if local
        // account can create Custom Avatar Items: An error occurred" and
        // treated the account as unable to create shirts.
        return Ok(new Dictionary<string, object?>
        {
            ["Success"] = allowed,
            ["Error"] = allowed ? null : "Custom avatar item creation is not available for this account.",
        });
    }

    [HttpGet("isCreationEnabled")]
    public IActionResult IsCreationEnabled() => Content("true", "application/json");

    [HttpGet("isRenderingEnabled")]
    public IActionResult IsRenderingEnabled() => Content("true", "application/json");

    /// <summary>Bare JSON integer. The client's IHLMDLKOLNB pricing config is
    /// built CLIENT-side: HCBOHHEACPK sends through FDKKOPAPDGF&lt;Int32&gt;
    /// (RecNet.Runtime/MPBLNLMCEDL.txt:6922 — the same generic token
    /// 0x18847B0B8 as the bare-Int32 itemOwnershipLimit call at :2981) and
    /// continues with <c>&lt;GetPricingConfig&gt;b__69_0(Int32 minimumPrice)</c>
    /// (MPBLNLMCEDL_NestedType___c.txt:286). An object body failed the Int32
    /// parse, so the designer's public-price floor never loaded.</summary>
    [HttpGet("minPriceForPublicItem")]
    public IActionResult MinPriceForPublicItem()
        => Content(MinPublicItemPrice.ToString(System.Globalization.CultureInfo.InvariantCulture), "application/json");

    /// <summary>GET api/customAvatarItems/v1/design — hand back the caller's
    /// saved in-progress shirt design. Verb ordinal 0 = GET
    /// (RecNet.Runtime/MPBLNLMCEDL.txt:4782-4783); only POST was registered,
    /// so the designer logged "Unable to get custom avatar design info" every
    /// time it opened.
    ///
    /// The response keys are the four NCMMAGDIBND's reader registers
    /// (INLPIKBODME).
    ///
    /// Returns an empty design rather than 404 when nothing is saved so the
    /// designer opens clean instead of showing the error toast.</summary>
    [HttpGet("design")]
    [Authorize]
    public async Task<IActionResult> GetDesign()
    {
        var pid = this.RequireCurrentPlayerId();
        var design = await LoadDesignAsync(pid) ?? new StoredDesign();
        return Ok(new
        {
            CreatorAccountId = (int)pid,
            BaseAvatarItemId = TemplateId(design.BaseAvatarItemId),
            DesignFilename = design.ImageName,
            BaseAvatarItemColor = design.Color,
        });
    }

    /// <summary>PUT api/customAvatarItems/v1/design — save the in-progress
    /// shirt texture. The route only accepted POST, so the designer could
    /// never persist a design ("Unable to save custom avatar design").
    ///
    /// Verb ordinal 3 = PUT with a multipart body: named param
    /// <c>"metadata"</c> plus a file part <c>"design"</c> with filename
    /// <c>"file.bin"</c>
    /// (RecNet.Runtime/MPBLNLMCEDL_NestedType_OPEGIAOIHMA.txt:200-227). The
    /// metadata object GIOBJIGEMNG holds just two properties — a
    /// Nullable&lt;Int32&gt; base avatar item id at +0x10 and the "#RRGGBB"
    /// colour string at +0x18 (GIOBJIGEMNG.txt:3-43), written from the
    /// FKCJDHHJAFF(texture, color, baseItemId) args at MPBLNLMCEDL.txt:4652-4654.
    /// The client's return type is status-only (LDGADANDBIO), so a bare 200
    /// is the whole contract.</summary>
    [HttpPut("design")]
    [Authorize]
    [Consumes("multipart/form-data", "application/x-www-form-urlencoded", "application/json")]
    public async Task<IActionResult> SaveDesign()
    {
        var pid = this.RequireCurrentPlayerId();
        var req = await ReadDesignRequestAsync();
        var existing = await LoadDesignAsync(pid);

        var design = new StoredDesign
        {
            BaseAvatarItemId = req.BaseAvatarItemId ?? existing?.BaseAvatarItemId,
            Color = Trim(req.BaseAvatarItemColor, 64) is { Length: > 0 } color ? color : existing?.Color ?? string.Empty,
            ImageName = existing?.ImageName ?? string.Empty,
        };

        // The texture arrives as the "design" part; accept any single file
        // part as a fallback for a client that names it differently.
        var file = Request.HasFormContentType
            ? Request.Form.Files.GetFile("design") ?? Request.Form.Files.FirstOrDefault()
            : null;
        if (file is not null && file.Length > 0)
        {
            var bytes = await ReadFileBytesAsync(file);
            var blobName = DesignImageBlobName(pid);
            await PutBlobAsync(blobName, bytes, SniffImageContentType(bytes), "custom avatar design");
            design.ImageName = blobName;
        }

        await SaveDesignAsync(pid, design);
        return Ok();
    }

    /// <summary>DELETE api/customAvatarItems/v1/design — discard the saved
    /// design. Verb ordinal 4 on the same literal
    /// (RecNet.Runtime/MPBLNLMCEDL.txt:4862-4864); without it the client
    /// logged "Unable to delete custom avatar item design".
    ///
    /// <see cref="IObjectStorage"/> has no delete operation, so the record is
    /// tombstoned (a Deleted marker that <see cref="LoadDesignAsync"/> reads
    /// as "no design") and the texture object is truncated to zero bytes so
    /// the pixels really are gone.</summary>
    [HttpDelete("design")]
    [Authorize]
    public async Task<IActionResult> DeleteDesign()
    {
        var pid = this.RequireCurrentPlayerId();
        await SaveDesignAsync(pid, new StoredDesign { Deleted = true });
        await PutBlobAsync(DesignImageBlobName(pid), Array.Empty<byte>(), "image/png", "custom avatar design");
        return Ok();
    }

    /// <summary>The 2023-03-21 client buys custom items through the
    /// <c>econ/</c> host prefix — <c>econ/customAvatarItems/v1/{id}/purchase</c>
    /// — which was never registered, so every custom-shirt purchase 404'd. The
    /// rooted route below is an alias onto the same handler. <c>requestedPrice</c>
    /// arrives as a query param and is validated against the item's real price
    /// so a tampered client can't buy at its own number.
    ///
    /// The value is JEFHGGIDKEG {Balance, CurrencyType, BalanceType, Data},
    /// where Data is the bought item (KCMDEFMLDJF reads it with ANNOJCNMHIG,
    /// the item's own reader). Without it the game takes the purchase for
    /// failed and still shows "Buy". A refusal is <c>success:false</c> in the
    /// envelope around it. The creator gets what the buyer pays.</summary>
    [HttpPost("/econ/customAvatarItems/v1/{id:guid}/purchase")]
    [HttpPost("{id:guid}/purchase")]
    [Authorize]
    [RecNetEnvelope(Noun = "item")]
    public async Task<IActionResult> Purchase(Guid id)
    {
        var pid = this.RequireCurrentPlayerId();
        // Two clicks wait for each other here, so the second one sees that
        // it is paid for already.
        await using var tx = await db.Database.BeginTransactionAsync();
        await db.CurrencyBalances.Where(c => c.PlayerId == pid && c.CurrencyType == TokenCurrency)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.UpdatedAt, DateTime.UtcNow));
        var item = await db.CustomAvatarItems.FirstOrDefaultAsync(i => i.PublicId == id
            && (i.IsPublic || i.ItemType == (int)WireAccessibility.Unlisted));
        if (item is null) return NotFound();
        if (await db.CustomAvatarItemOwnership.AnyAsync(o => o.PlayerId == pid && o.CustomAvatarItemId == item.Id))
            return Ok(BoughtWire(await level.GetBalanceAsync(pid, TokenCurrency), item));

        // requestedPrice is baked into the URL the client formats —
        // "{0}/v1/{1}/purchase/?requestedPrice={2}"
        // (RecNet.Runtime/MPBLNLMCEDL.txt:5084). It is the price the player was
        // SHOWN, so a value below the real price means the listing moved under
        // them (or the request was tampered with); reject instead of silently
        // charging more than the confirmation dialog said.
        var requestedPrice = int.TryParse(Request.Query["requestedPrice"].FirstOrDefault(), out var rp) ? rp : (int?)null;
        if (requestedPrice is { } shown && shown < item.Price)
            return Conflict(new { Error = "price_changed" });

        var balance = await level.GetBalanceAsync(pid, TokenCurrency);
        if (balance < item.Price)
            return Conflict(new { Error = "insufficient_funds" });

        var newBalance = await level.GrantCurrencyAsync(pid, TokenCurrency, -item.Price, $"customAvatarItem:{item.PublicId}");
        await EnsureOwnershipAsync(pid, item.Id);
        item.PurchaseCount += 1;
        item.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();
        await level.GrantCurrencyAsync(item.CreatorPlayerId, TokenCurrency, item.Price, $"sellCustomAvatarItem:{item.PublicId}");
        await tx.CommitAsync();
        return Ok(BoughtWire(newBalance, item));
    }

    private const int TokenCurrency = 2;

    private static object BoughtWire(long balance, CustomAvatarItemEntity item) => new
    {
        Balance = balance,
        CurrencyType = TokenCurrency,
        BalanceType = 0,
        Data = ToWire(item),
    };

    /// <summary>POST api/customAvatarItems/v1/{id}/report — file a moderation
    /// report against another player's custom shirt. No report route was
    /// registered anywhere on the server, so the report dialog's "Submit"
    /// button 404'd and the client toasted "Unable to report custom avatar
    /// item {0}".
    ///
    /// Verb ordinal <c>dl=2</c> = POST, on the URL
    /// String.Format("{0}/v1/{1}/report") over "api/customAvatarItems"
    /// (RecNet.Runtime/MPBLNLMCEDL.txt:4261-4275; the failure literal is
    /// :4301). The body is RAW JSON — JsonConvert.SerializeObject of a
    /// JEHCPEEKMML handed straight to BNDIAONDFFF.FJLLPHFOOJJ (:4252-4256,
    /// :4282), NOT form-urlencoded — so the body is read here instead of
    /// model-bound, exactly like PUT {id} above.
    ///
    /// The issuing method IALGIAGBJMA (:4079) parses the answer through
    /// BFDGEKKNAPB.PEFKBAEAOPD (:4294), so it must be <c>{Success, Error}</c>.
    /// The body keys are ReportCategory, Details and ReportedPlayerId
    /// (JEHCPEEKMML's formatter OBACBEGPKAK).
    ///
    /// The reason enum IS readable: LGEPGEHKNAG.KFCMACCLDEJ in the 2023.06
    /// dump (dump.cs:1250039-1250044) — CoC_Discriminatory=0, CoC_Sexual=1,
    /// CoC_Trolling=2, Misleading=3, Other=4, InappropriateClothing=5. That is
    /// a DIFFERENT numbering from <see cref="ReportEntity.Category"/>'s
    /// RoomieReportCategory convention (Harassment=1 … Other=5), so the
    /// ordinal is stored verbatim and the readable name is written into the
    /// message — otherwise a moderator reading the shared queue cannot tell a
    /// CoC_Sexual=1 clothing report from a Harassment=1 player report.
    ///
    /// <see cref="ReportEntity"/> has no custom-avatar-item column and adding
    /// one is a migration, so the reported item's guid is carried in the
    /// stored text — the same thing the sibling screen-share report handler
    /// does with its image/instance evidence. That marker prefix is also what
    /// makes the duplicate check below work.</summary>
    [HttpPost("{id:guid}/report")]
    [Authorize]
    public async Task<IActionResult> Report(Guid id)
    {
        var pid = this.RequireCurrentPlayerId();
        var item = await db.CustomAvatarItems.FirstOrDefaultAsync(i => i.PublicId == id);
        if (item is null) return NotFound();
        // The report button only renders on someone else's item, so this is an
        // impossible UI state; reject rather than pollute the queue.
        if (item.CreatorPlayerId == pid) return BadRequest(new { error = "cannot_report_own_item" });

        var req = ParseJson<ReportRequest>(await ReadBodyAsync());
        // The dialog refuses to submit without a category ("Cannot report
        // custom clothing without a report category." —
        // Assembly-CSharp/RRUI/Data/CustomAvatarItemReportModel.txt:1941), so
        // a missing reason means a non-stock caller; bucket it as Other=4.
        var reason = req.ReportCategory ?? 4;

        // The reported account is always the item's creator, which the row
        // already targets, so ReportedPlayerId adds nothing to keep.
        var context = new List<string> { $"reason={ReportReasonName(reason)}({reason})" };

        var details = (req.Details ?? string.Empty).Trim();
        var message = $"{ReportMarker(id)}{string.Join(' ', context)}] {details}".Trim();
        if (message.Length > 1000) message = message[..1000];

        // One open report per (reporter, item): the dialog is re-openable and
        // the client retries on a failed submit, so without this a single
        // annoyed player can flood the moderation queue.
        var marker = ReportMarker(id);
        var duplicate = await db.Reports.AnyAsync(r =>
            r.ReporterPlayerId == pid && r.ResolvedAt == null && r.Message.StartsWith(marker));
        if (duplicate)
        {
            logger.LogInformation(
                "[customAvatarItems] duplicate report of {PublicId} by {Pid} ignored", id, pid);
            return RecNetResults.Ok();
        }

        db.Reports.Add(new ReportEntity
        {
            ReporterPlayerId = pid,
            TargetPlayerId = item.CreatorPlayerId,
            Category = reason,
            Message = message,
        });
        await db.SaveChangesAsync();
        logger.LogInformation(
            "[customAvatarItems] reported {PublicId} (creator {Creator}) by {Pid} reason={Reason}",
            id, item.CreatorPlayerId, pid, ReportReasonName(reason));
        return RecNetResults.Ok();
    }

    /// <summary>Prefix every stored custom-item report with the item guid so
    /// the row is attributable without a dedicated column, and so the
    /// duplicate check can find prior reports with a plain LIKE.</summary>
    private static string ReportMarker(Guid id) => $"[customAvatarItem {id:D} ";

    /// <summary>LGEPGEHKNAG.KFCMACCLDEJ, verbatim from the 2023.06 dump
    /// (dump.cs:1250039-1250044). Index IS the wire ordinal.</summary>
    private static readonly string[] ReportReasonNames =
    {
        "CoC_Discriminatory", "CoC_Sexual", "CoC_Trolling",
        "Misleading", "Other", "InappropriateClothing",
    };

    private static string ReportReasonName(int reason) =>
        reason >= 0 && reason < ReportReasonNames.Length ? ReportReasonNames[reason] : "Unknown";

    private async Task EnsureOwnershipAsync(long playerId, long itemId)
    {
        if (await db.CustomAvatarItemOwnership.AnyAsync(o =>
            o.PlayerId == playerId && o.CustomAvatarItemId == itemId))
        {
            return;
        }

        db.CustomAvatarItemOwnership.Add(new CustomAvatarItemOwnershipEntity
        {
            PlayerId = playerId,
            CustomAvatarItemId = itemId,
        });
        await db.SaveChangesAsync();
    }

    /// <summary>Collect the bulk request's guid list. The 2023 client's key is
    /// <c>"customAvatarItemIds"</c> (MPBLNLMCEDL_NestedType_KKEBBAAGHAM.txt:242);
    /// older callers use ids/itemIds. Which transport the request builder picks
    /// for a POST collection param isn't decidable from ISIL, so all three are
    /// read: raw JSON body, form fields and query pairs. The body is read
    /// manually — a [FromBody] parameter would 415 a form-encoded POST before
    /// the handler ran.</summary>
    private async Task<List<Guid>> ReadIdsAsync()
    {
        var result = new List<Guid>();
        void AddCsv(string? value)
        {
            foreach (var part in (value ?? string.Empty)
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                if (Guid.TryParse(part, out var id)) result.Add(id);
        }

        if ((Request.ContentLength ?? 0) > 0
            && Request.ContentType?.Contains("json", StringComparison.OrdinalIgnoreCase) == true)
        {
            try
            {
                using var doc = await JsonDocument.ParseAsync(Request.Body);
                var root = doc.RootElement;
                // Either a bare guid array or an object carrying one under any
                // of the accepted key spellings.
                if (root.ValueKind == JsonValueKind.Array)
                {
                    AddJsonGuids(root, result);
                }
                else if (root.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in root.EnumerateObject())
                    {
                        if (!IdListKeys.Contains(prop.Name)) continue;
                        if (prop.Value.ValueKind == JsonValueKind.Array) AddJsonGuids(prop.Value, result);
                        else if (prop.Value.ValueKind == JsonValueKind.String) AddCsv(prop.Value.GetString());
                    }
                }
            }
            catch (JsonException)
            {
            }
        }

        foreach (var pair in Request.Query)
        foreach (var value in pair.Value)
            AddCsv(value);

        if (Request.HasFormContentType)
        {
            var form = await Request.ReadFormAsync();
            foreach (var field in form)
            {
                if (!IdListKeys.Contains(field.Key)) continue;
                foreach (var value in field.Value) AddCsv(value);
            }
        }

        return result.Distinct().Take(200).ToList();
    }

    private static void AddJsonGuids(JsonElement array, List<Guid> into)
    {
        foreach (var el in array.EnumerateArray())
            if (el.ValueKind == JsonValueKind.String && Guid.TryParse(el.GetString(), out var id))
                into.Add(id);
    }

    /// <summary>Accepted spellings of the bulk guid-list key. Case-insensitive
    /// set so "customAvatarItemIds" / "CustomAvatarItemIds" both land.</summary>
    private static readonly HashSet<string> IdListKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "customAvatarItemIds", "ids", "itemIds",
    };

    /// <summary>The fields of a create, update or design save: the designer's
    /// multipart bodies wrap them in a <c>"metadata"</c> form field holding JSON
    /// (MPBLNLMCEDL.txt:1362, MPBLNLMCEDL_NestedType_OPEGIAOIHMA.txt:210),
    /// PUT {id} sends the JSON raw.</summary>
    private async Task<DesignRequest> ReadDesignRequestAsync() => ParseJson<DesignRequest>(
        Request.HasFormContentType
            ? (await Request.ReadFormAsync())["metadata"].FirstOrDefault() ?? string.Empty
            : await ReadBodyAsync());

    private async Task<string> ReadBodyAsync()
    {
        using var reader = new StreamReader(Request.Body);
        return await reader.ReadToEndAsync();
    }

    private static readonly JsonSerializerOptions RequestJson = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private static T ParseJson<T>(string json) where T : new()
    {
        if (string.IsNullOrWhiteSpace(json)) return new T();
        try { return JsonSerializer.Deserialize<T>(json, RequestJson) ?? new T(); }
        catch (JsonException) { return new T(); }
    }

    /// <summary>ItemType holds the wire Accessibility; IsPublic is the flag the
    /// listings filter on. An unlisted shirt is reachable by id only.</summary>
    private static void SetAccessibility(CustomAvatarItemEntity item, WireAccessibility accessibility)
    {
        item.ItemType = (int)accessibility;
        item.IsPublic = accessibility == WireAccessibility.Public;
    }

    /// <summary>Pick out the create request's two file parts. Named lookup
    /// first ("thumbnailImage" / "design", both sent with filename
    /// "file.bin" — MPBLNLMCEDL.txt:1372-1390), then positional order as a
    /// fallback.</summary>
    private (IFormFile? Thumbnail, IFormFile? Asset) ReadItemFileParts()
    {
        if (!Request.HasFormContentType) return (null, null);
        var files = Request.Form.Files;
        if (files.Count == 0) return (null, null);
        var thumbnail = files.GetFile("thumbnailImage") ?? files.GetFile("thumbnail");
        var asset = files.GetFile("design") ?? files.GetFile("asset");
        if (thumbnail is null && asset is null)
        {
            thumbnail = files[0];
            asset = files.Count > 1 ? files[1] : null;
        }

        return (thumbnail?.Length > 0 ? thumbnail : null, asset?.Length > 0 ? asset : null);
    }

    /// <summary>Persist one uploaded image part and return its BlobName. Same
    /// shape as the images controller: S3 (or the disk fallback) holds the
    /// bytes, a RoomDataBlobs row keeps the uploader audit trail, and the
    /// cdn serves it straight off the BlobName.</summary>
    private async Task<string> StoreImageBlobAsync(long playerId, IFormFile file, string what)
    {
        var bytes = await ReadFileBytesAsync(file);
        var contentType = SniffImageContentType(bytes);
        var blobName = $"img_p{playerId}_{Guid.NewGuid():N}.{(contentType == "image/jpeg" ? "jpg" : "png")}";
        await PutBlobAsync(blobName, bytes, contentType, what);
        db.RoomDataBlobs.Add(new RoomDataBlobEntity
        {
            RoomId = 0,
            BlobName = blobName,
            UploadedByPlayerId = playerId,
            UploadedAt = DateTime.UtcNow,
            ReferencedFilenamesCsv = string.Empty,
        });
        return blobName;
    }

    private static async Task<byte[]> ReadFileBytesAsync(IFormFile file)
    {
        using var ms = new MemoryStream();
        await file.CopyToAsync(ms);
        return ms.ToArray();
    }

    /// <summary>The parts are sent with filename "file.bin" and no usable
    /// content type, so sniff the magic bytes instead of trusting either.</summary>
    private static string SniffImageContentType(byte[] bytes) =>
        bytes.Length >= 4 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47 ? "image/png"
        : bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF ? "image/jpeg"
        : "image/png";

    private async Task PutBlobAsync(string blobName, byte[] bytes, string contentType, string what)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var (bucket, key) = BlobRouter.Route(blobName);
            await storage.PutAsync(bucket, key, bytes, contentType, timeout.Token);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "[customAvatarItems] storing {What} blob {Blob} failed", what, blobName);
        }
    }

    // ── In-progress shirt design ────────────────────────────────────────────
    // The designer's draft (base item + colour + texture) has no table in this
    // schema and adding one is a migration, so it lives in object storage
    // under two deterministic per-player blob names: overwrite-in-place on
    // save, tombstoned on delete.
    private static string DesignMetaBlobName(long playerId) => $"caidesign_p{playerId}.json";

    private static string DesignImageBlobName(long playerId) => $"caidesign_p{playerId}.png";

    private async Task<StoredDesign?> LoadDesignAsync(long playerId)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var (bucket, key) = BlobRouter.Route(DesignMetaBlobName(playerId));
            var bytes = await storage.GetAsync(bucket, key, timeout.Token);
            if (bytes is null || bytes.Length == 0) return null;
            var design = JsonSerializer.Deserialize<StoredDesign>(
                bytes,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            return design is null || design.Deleted ? null : design;
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            logger.LogWarning(ex, "[customAvatarItems] unreadable saved design for player {Pid}", playerId);
            return null;
        }
    }

    private Task SaveDesignAsync(long playerId, StoredDesign design) =>
        PutBlobAsync(
            DesignMetaBlobName(playerId),
            JsonSerializer.SerializeToUtf8Bytes(design),
            "application/json",
            "custom avatar design record");

    /// <summary>NOAAFNFJPFB: exactly the keys its reader (ANNOJCNMHIG)
    /// registers. <c>DesignFilename</c> is the shirt texture other players
    /// download, <c>ThumbnailImageFilename</c> the card art.</summary>
    public static object ToWire(CustomAvatarItemEntity item) => new
    {
        CustomAvatarItemId = item.PublicId,
        CreatorAccountId = (int)item.CreatorPlayerId,
        item.Name,
        item.Description,
        item.Price,
        Accessibility = item.IsPublic ? (int)WireAccessibility.Public : item.ItemType,
        item.IsFeatured,
        BaseAvatarItemId = TemplateId(item.BaseAvatarItemId),
        BaseAvatarItemColor = item.Color,
        DesignFilename = item.AssetName,
        ThumbnailImageFilename = item.ImageName,
        item.CreatedAt,
        ModifiedAt = item.UpdatedAt,
    };

    /// <summary>What was made while the server didn't send the client the
    /// id of the shirt template has 0, which is no template.</summary>
    private static int TemplateId(int? sent) => sent is > 0 ? sent.Value : AvatarItemsController.CustomShirtId;

    private static string Trim(string? value, int max)
    {
        var s = (value ?? string.Empty).Trim();
        return s.Length <= max ? s : s[..max];
    }

    /// <summary>The designer's in-progress draft, as persisted to the
    /// per-player <c>caidesign_p&lt;id&gt;.json</c> object (see
    /// <see cref="LoadDesignAsync"/>). Mirrors the three payload properties of
    /// the client's design DTOs — the metadata object GIOBJIGEMNG carries the
    /// nullable base-item id and the "#RRGGBB" colour, and the texture arrives
    /// as the separate "design" file part whose stored blob name lands in
    /// <see cref="ImageName"/>.
    ///
    /// <see cref="Deleted"/> is the tombstone: <see cref="IObjectStorage"/>
    /// exposes no delete operation, so DELETE design overwrites the record with
    /// a deleted marker and LoadDesignAsync reports it as "no saved design".
    /// Public properties with setters because the round-trip goes through
    /// System.Text.Json.</summary>
    public sealed class StoredDesign
    {
        public int? BaseAvatarItemId { get; set; }

        public string Color { get; set; } = string.Empty;

        public string ImageName { get; set; } = string.Empty;

        public bool Deleted { get; set; }
    }

    /// <summary>JEHCPEEKMML, also sent with the reported player's id.</summary>
    public sealed class ReportRequest
    {
        public int? ReportCategory { get; set; }
        public string? Details { get; set; }
    }

    /// <summary>The union of the client's three request bodies: create
    /// (DCKDCBDHDKI, all of these), update (MOBHOFPIIIJ, without the base item)
    /// and design save (GIOBJIGEMNG, the base item only). Absent members stay
    /// null.</summary>
    public sealed class DesignRequest
    {
        public string? Name { get; set; }
        public string? Description { get; set; }
        public int? Price { get; set; }
        public int? BaseAvatarItemId { get; set; }
        /// <summary>"#RRGGBB".</summary>
        public string? BaseAvatarItemColor { get; set; }
        public WireAccessibility? Accessibility { get; set; }
    }
}
