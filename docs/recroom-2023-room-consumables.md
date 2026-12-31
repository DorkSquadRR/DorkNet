# Rec Room 2023.03.21 — shop wire contracts (watch Shop tab + room consumables)

How the March-2023 client's in-room shop works
(`RecRoom.Systems.RoomConsumablesManager`) and the exact wire shapes
DorkNet serves for it. Everything here was verified against the
2023.03.21 ISIL dump (`RecNet.Runtime` Utf8Json formatters) and the
Cpp2IL dummy DLLs — key names, field types, and enum values are read
from the binary, not guessed.

Server implementation: `DorkNet.Server/Controllers/API/RoomConsumables/RoomConsumablesController.cs`
backed by the `RoomConsumables` + `RoomConsumableOwnership` tables.
Integration coverage: `DorkNet.Server.Tests/RoomConsumablesShopTests.cs`.

## Why this exists (the crash)

On every room join the client fetches
`GET api/roomconsumables/v1/roomConsumable/room/{roomId}/me` and feeds
the rows to `RoomConsumablesManager`. The row-processing method
(`ODAIDLGODIK.FBDIGFOANBG`) dereferences the row's `Consumable` desc
**unconditionally**. If the server's JSON keys don't match, Utf8Json
leaves the field null and the client throws
`NullReferenceException` → unobserved task exception → "Uploading Crash
Report" in `Player.log`, and the shop is dead for the session. The old
DorkNet endpoint sent `Id`/`ConsumableItemDesc`/`CreatedAt` (keys
borrowed from the *gift* DTO, which really does use
`ConsumableItemDesc`) — the 2023 room-consumable DTO does not.

## Endpoints (client literals)

Base `{0}` = `api/roomconsumables`. Route literals are case-mixed on
the wire (`roomConsumable` vs `roomconsumable`); ASP.NET matches both.

| Verb | Path | Purpose |
|---|---|---|
| GET | `{0}/v1/roomConsumable/room/{roomId}` | room catalog (shop shelf) |
| GET | `{0}/v1/roomConsumable/room/{roomId}/me` | caller's inventory, fetched on room join |
| GET | `{0}/v1/roomConsumable/{id}` | single desc |
| GET | `{0}/v1/roomConsumable/{id}/isOwned` | "do non-creators hold stock" (bare bool) |
| POST | `{0}/v1/roomConsumable` | create (no id in body) / update (id in body); body = desc DTO |
| DELETE | `{0}/v1/roomConsumable/{id}` | soft delete; response = `{Status, Consumable}` |
| POST | `{0}/v1/roomconsumable/{id}/purchase/tokens` | buy one with tokens |
| POST | `{0}/v1/roomconsumable/{id}/purchase/currency` | buy one with a room currency |
| POST | `{0}/v1/roomConsumable/{id}/consume` | spend one unit |

## Who pays and who earns

The same rules hold for consumables, room keys (`buyRoomKey`,
`PurchaseRoomKeyWithCurrency`) and packs of a room currency
(`roomCurrencies/v2/purchase`); the server keeps them in `RoomEarningsService`.

- **Owners pay nothing.** For a player with role 30 (co-owner) or higher in the
  room they are in, the client shows a price of 0 and "As an owner of this room,
  you will not be charged for this purchase." (`MFDJOKOMILJ..ctor`), and sends 0
  as the price it agreed to. The server accepts 0 from the room's creator and
  accepted co-owners only; from anybody else it is a price that doesn't match.
- **Tokens go to the owners.** `earningsDistribution` decides how: Equal
  (0, the default) shares them between the creator and the co-owners, Custom (1)
  uses the percentages, which must total 100. Tokens that can't be split, and the
  share of somebody who is no longer an owner, go to the creator. Only the
  creator can change it. Room currencies are not paid out to anybody.

## DTOs

Consumable desc (`MOONCMIECPL`, formatter `HJPEABLEEKL`):

```json
{
  "RoomConsumableId": "guid",
  "RoomId": 116,
  "Name": "Cola",
  "Description": "…",
  "ImageName": "…",
  "PriceAndCurrency": { "Price": 10, "CurrencyId": null }
}
```

`CurrencyId` null (or all zeros) = token-priced; otherwise a room-currency PublicId.
The desc also has a client-side `CreatedAt` field but it is **not** a
wire key.

Inventory row (`HOMJKAOHGDG`, formatter `CICEHLNDLDE`):

```json
{
  "RoomConsumableId": "guid",
  "AccountId": 4,
  "Count": 1,
  "ConcurrencyCode": "guid",
  "ModifiedAt": "2026-07-07T12:00:00Z",
  "Consumable": { …desc… }
}
```

`AccountId` is int32 on the wire. `Consumable` must never be null (see
crash above).

## Concurrency model

Each (player, consumable) stack carries an opaque `ConcurrencyCode`
Guid. Purchase and consume requests send
`{ CurrentConcurrencyCode, NewConcurrencyCode }` — the **client
generates the new code** and adopts it locally on success (the purchase
response carries no inventory row), so the server must store
`NewConcurrencyCode` verbatim or the next consume fails with
`ConcurrencyCodeMismatch` (32). On a mismatch the server returns the
current row so the client can resync.

Purchase body (`ILNJDMFNOCD`, formatter `JEBCHNDADKK`):

```json
{
  "ConcurrencyCodes": { "CurrentConcurrencyCode": null, "NewConcurrencyCode": "guid" },
  "ExpectedPriceAndCurrency": { "Price": 10, "CurrencyId": null }
}
```

Consume body is the bare code pair (`CFOBCEPBBHA`, formatter
`JKJHOAKNOCF`): `{ "CurrentConcurrencyCode": "guid", "NewConcurrencyCode": "guid" }`.

## Responses

Create/update (`GFKDAADENEE`): `{ "Status": 0, "Consumable": {…desc…} }`.
Delete: the same `{ "Status": 0, "Consumable": {…desc…} }`, with the deleted item.
Consume (`BGHBAILNNJJ`, formatter `LPFAFIGAIOE`):
`{ "Status": 0, "InventoryItem": {…inventory row…} }`.

Token purchase (`MJKFEHPIDME`, formatter `HJOKFJKKEJM`):

```json
{
  "OperationResult": 0,
  "BalanceUpdateResult": 0,
  "TokenBalanceResponse": { "CurrencyType": 2, "Balance": 4990, "Platform": 0 }
}
```

Room-currency purchase (`DEILBLCDNEA`, formatter `IDBFKCFEAHM`) swaps
the last key for
`"CurrencyBalanceResponse": { "AccountId", "CurrencyId", "Balance", "ModifiedAt" }`.

## Enums

`RoomConsumableStatus` (`DLDNGEDFMOJ`) — used by create/update/delete/consume:
`0 Success, 4 RoomConsumableNotFound, 7 PlayerDoesntHavePermission,
13 MaxConsumablesInRoom, 15 RoomIdMissing, 17 PriceOrCurrencyMissing,
18 CurrencyNotFound, 21/22 PriceTooLow/HighTokens, 23/24 NameTooShort/Long,
27 DescriptionTooLong, 32 ConcurrencyCodeMismatch,
33 PlayerDoesNotOwnConsumable, 36 RoomNotFound` (full 0–42 list in the
dummy DLL).

Token-purchase `OperationResult` (`CABBDKFODEC`):
`0 OK, 1 TooManyRequests, 2 NotEnoughCredit, 3 AlreadyOwned,
4 NoItemAvailable, 5 CouponNotApplicable, 6 RequestedPriceDoesNotMatch,
7 RequestedAmountNotAllowed, 8 PlayerNotEligible,
9 RequestCannotBeRefunded, 10 PlayerNotApproved`.

Currency-purchase result (`GACBLALELBP`): `0 Success, 1 NotEnoughCredit`.

## Watch Shop tab (storefronts)

The 2023 Shop tab is fed by two calls, both with shapes that changed
since 2020:

1. `GET api/storefronts/v3/giftdropstore/{id}` → `HOEGLKNEIOF`
   (formatter GNMDEJJAHCJ): `{ StorefrontType, StoreItems, NewUntil,
   NextUpdate, SubscriberDiscountPercent }`. Members pay that percentage
   less, and everyone is a member (`Services/RecRoomPlus.cs`). Each StoreItems row
   (JCCCKDCHMLG, formatter POGBAGAHGIA) is
   `{ PurchasableItemId, Type (0=GiftDrop enum MDCCOLGHBMN), Prices:
   [{CurrencyType, Price, StorefrontSaleData}], SubscriberPrices,
   IsFeatured, AvailableAt, AvailableUntil, NewUntil, GiftDrop: {…} }`.
   **`GiftDrop` is SINGULAR** — the 2020 `GiftDrops` array key is
   ignored by the 2023 formatter, and a missing/null `GiftDrop` makes
   `RRUI.Data.StoreItemListModel`'s per-item filter predicate NRE on
   every row (bools/Rarity/type reads on the null desc), so the Shop
   tab renders empty. DorkNet ships both keys.

   The inner `GiftDrop` (EFFIEFEFHHB, formatter EMBCEDNHFLB) keys:
   `GiftDropId (int), FriendlyName, Tooltip, TagList (CSV string),
   ConsumableItemDesc (string), AvatarItemDesc (string descriptor),
   AvatarItemType (int?), EquipmentPrefabName, EquipmentModificationGuid,
   IsQuery, Unique, SubscribersOnly, Rarity (0/10/20/30/50 enum
   BGDEDNBFOCH), AvatarItemId (**Int32** — putting the descriptor
   string here makes the strict reader throw
   `expected:'Number Token'` → "Malformed Response" for the whole
   storefront payload; the descriptor string belongs in
   AvatarItemDesc), CurrencyType, Currency (enum EAFDEJBEFJB,
   RecCenterTokens=2), Context (GiftContext enum IFKEEPDDNBC),
   ItemSetId (int?), ItemSetFriendlyName`. AvatarItemType is the
   nullable enum ONHCNMLCFMN (Outfit=0, HairDye=1, CustomOutfit=2).

2. `GET api/storefronts/v1/toptoday` → a **bare `List<int>` of
   PurchasableItemIds** (client DCFKEFHJAGC.IDCIMNLBINC), resolved
   against the gift-drop cache with "Could not find purchasable
   giftdrop with purchasableItemId {0}" warnings for unknown ids.
   Serving item objects here (the old `/all` alias) breaks the featured
   fetch entirely.

Everything a player can wear is either in this answer or free from the start.
Four pieces are neither: the two custom-clothing templates, and the "Boots
(Full Body)" and "Shorts (Full Body)" (outfit types 301 and 300). Those belong
to the full-body avatar (`GlobalModel.FullBodyAvatarsEnabled`), which is off.
Without it the game shows and sells them, but whoever puts them on is no
longer drawn, not even in the mirror.

The client sorts a row into a clothing tab by the outfit type of its avatar
item (`StoreItemListModel.FOGBGGODODE`): 0 hats, 2 and 20 hair and beards, 3,
10, 100, 102 and 103 accessories (3 is ears), 101 and 105 shirts, 200 wrists.
A type without a tab (104 and 203, team clothes) shows under all clothes and
in the search.

Coverage: `DorkNet.Server.Tests/WatchShop2023Tests.cs`, `StoreCatalogTests.cs`.

## Shop Consumables tab (food / potions / KO / camera film)

The Shop's Consumables tab is fed by the same `giftdropstore` rows as
Clothing; a row is a consumable when its `GiftDrop.ConsumableItemDesc`
is set and it carries no avatar item (`AvatarItemDesc` empty,
`AvatarItemType` null). `ConsumableItemDesc` is the consumable's **guid**
(e.g. `JfnVXFmilU6ysv-VbTAe3A`): the client's lookup (`EDLDOHCMJNI`) is
keyed by it, everywhere the field appears (shop, backpack, gifts, pushes).
With the prefab name (`[FoodConsumable_RootBeer]`) the item has no
category and no picture, so the Food filter stays empty.

A permanent hair dye is not a consumable: `AvatarItemType` is 1,
`AvatarItemDesc` is the hair colour's guid and `ConsumableItemDesc` is empty.

The catalog of consumables lives in the client's baked
`ConsumableCollectionRuntimeConfig` MonoBehaviour (in `resources.assets`,
path_id 234695 for 2023.03.21). Each record is
`[ desc "[Family_Name]" ][ guid 22ch ][ display name ][ int family ]
[ tool desc ]`; families: CameraFilter, Food, KO, HandPotion,
HeadPotion, VFX, HairDye, Coupon. Extracted (minus hair dyes, coupons,
and promo-only bubbly variants) to `DorkNet.Server/Data/consumables.json`
and seeded as `Category="consumable"` store rows;
`StoreService.TryGetConsumableItemDesc` resolves a seeded slug to its guid.

## Backpack: using food

What the client does (`ConsumableManager`, `BackpackScreen`, 2023.03.21):

1. It downloads `api/consumables/v2/getUnlocked` once, while starting. After
   that the backpack only changes through pushes `70` (added) and `71`
   (removed), so opening a box has to push `70` or the food is missing until the
   next start. Food taken out of a gift box before the client has its stack
   can't be picked up either (`ConsumableTool.KKPDMHKCMIG`).
2. **"Use" sends no request.** `Button_ToggleActiveState` spawns the food in
   front of the player and closes the watch. While it is out, its button is an
   X that puts it away again ("Added to your backpack!").
3. The food is used up when its pieces come out
   (`SpawnerConsumableTool.FADEDALFGIL`). Only then does the client lower the
   count by 1 and send `api/consumables/v1/consume`.
4. `Count` is not always a number of items. Every item has a limit in the
   client's own list (`ConsumableInfo.LimitType` / `LimitCount`, copied to
   `Data/consumables.json`):

   | Item | One of it is | `Count` means |
   |---|---|---|
   | food, sparklers | 1 use | how many |
   | camera film | 3 uses | photos left |
   | KO effect | 100 uses | KOs left |
   | High Five and Ego potion | 120 seconds | seconds left **in this bottle** |

   For uses the backpack shows the sum of `Count`; for seconds it shows the
   number of entries (`ConsumableModel.get_Count`), so every bottle is its own
   row (`PlayerInventory.Bottle`) with its own id. Drinking sends
   `consumables/v1/updateActive`, then `consume` with up to 60 seconds at a time.
5. It keeps a stack with 0 left until it gets `71`. `71` always removes the
   whole stack, whatever `Count` says, so it is sent only for the last one.

`IsTransferable` must be false for everything in the backpack: a pushed stack
with true is filed with the things to give away
(`ConsumableManager.PBCFOBKFPHK`).

Coverage: `DorkNet.Server.Tests/BackpackAndChallenges2023Tests.cs`.

## Purchases come in a gift box

`buyItem` (and `buyPurchaseReminder`) takes the tokens and packs the item in a
gift box, a `GiftPackages` row that names the store item (`SourceStoreItemId`).
**The player gets the item when the box is opened**, not when they pay:

1. The answer's `BalanceUpdates[0].Data` has the box, as `api/avatar/v2/gifts`
   lists it. A purchase for somebody else has none; the box is on that player's
   list and is pushed to them (31).
2. The client puts the box in the room, or opens it right away when there is no
   player to put it in front of (`MJPAMDOHGLI.JAIDLCPOIDH`). An unopened box
   stays on the gift list, so it is there again after a restart.
3. Opening it sends `api/avatar/v2/gifts/consume/`. The one request that marks
   the box opened hands out the item, so a repeated one gives nothing twice.
   Clothes: the client then downloads `api/avatar/v4/items` again and looks the
   item up in it (`OutfitManager.UnlockAvatarItemAndMarkNew`). Food: push `70`.

While the box is unopened the same item can't be bought again: `buyItem`
answers 3, "You already own this". The client counts clothes, skins and hair
dyes in unopened boxes as purchased as well
(`IsAvatarItemAlreadyPurchased`, `IsAlreadyPurchased`,
`IsHairDyeAlreadyPurchased`). Food can be bought again after opening the box,
and a present of food is always possible.

What was paid for stays in the box when the item is taken out of the store.
Boxes from before this rule were for show, the item had been handed out while
paying; `AvatarGiftsController.GivenWhenBought` recognises them.

Coverage: `DorkNet.Server.Tests/StoreBoxTests.cs`.

## Item names, prices and rarities

`DorkNet.Server/Data/store_catalog.json` has the shop name, token price and
rarity of every built-in item, by store slug. `tools/build-store-catalog.py`
builds it from the store captures in RecFlare (see `NOTICE`): the 2023 side
shops first, then the later general-store dump, which agrees with them.
Rows marked `estimated` were never listed for tokens in those captures
(quest rewards, most weapon skins, all gold skins); their price comes from
the item's other colours or from similar items of the same rarity.

Rows marked `free` are the clothes every player starts with. They aren't sold,
and a tile for one from before is removed at the next start. The items and the
number of colours per item match the game's own list of free clothes for 80 of
its 99 items; the rest differ by a few newer colours.

`equipment_skins.json` lists all 266 skins in the game's own
`EquipmentWardrobeRuntimeConfig`.

At every start `StoreService.SeedAsync` gives the built-in rows these names
and prices, also in an existing database. A row an admin changed keeps its
values, except that an old asset name ("Shirt 50sDress") is replaced once,
together with the old price of 1 token.

## Related: unprefixed 2023 commerce probes

The 2023 client also calls these commerce paths **without** the `api/`
prefix (same host as `api/catalog/...`); missing routes surface as
"CleanupPendingTransactions failed" + unobserved `HTTP Error 404`
crash reports at startup:

- `POST purchase/v1/cleanuppending` — ack (no pending IAP on DorkNet)
- `GET/POST purchase/v1/hasspentmoney` — bare `false`
- `GET reminder/currentTokenBundles/v2` — `[]` (no real-money offers)
- `POST purchase/v1/{initiatepurchase,processpurchase,completepurchase,cancelpurchase}`
  — aliased onto the existing `api/purchase/v1` handlers

All of these plus `/purchasecampaign` are owned by the Commerce service
in `DorkNetRouteOwnership`.
