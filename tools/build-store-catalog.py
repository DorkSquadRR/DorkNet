#!/usr/bin/env python3
"""Build DorkNet.Server/Data/store_catalog.json: shop name, price and rarity per item.

    python tools/build-store-catalog.py <recflare>/server/apps/econ/static

Names and prices come from the store captures RecFlare publishes (MIT, see NOTICE).
Token prices are read in this order:

  1. the 2023 side shops (sf2, sf102, sf300, ...),
  2. the later general-store dump, which agrees with those shops,
  3. an estimate: the item's other colours, else similar items of the same rarity.

The 2023 general-store file (sf3) is used for names and rarities only. Its prices are a
fixed amount per rarity, not what the shop charged. Estimated rows carry "estimated".

Rows with "free" are clothes every player starts with (default-avatar-items.json). The game's own
list has the same items and number of colours, but its dump doesn't say which colours.
"""
import collections
import glob
import json
import os
import re
import statistics
import sys

DATA = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "DorkNet.Server", "Data")
TOKENS = 2
SLOTS = ("Hat", "Shirt", "Head", "BackHead", "Hair", "Eye", "Wrist", "Neck", "Beard", "Mouth", "Pants", "Feet",
         "Accessory", "Belt", "Hand", "Glove", "Watch", "Pocket", "Torso")


# Names for items the captures never list, by asset name.
ITEM_NAMES = {
    "CurlyHelmetHair_Hair": "Curly Helmet Hair", "HelmetHair_Hair": "Helmet Hair",
    "TokyoMachine_Mouth": "Tokyo Machine Mask", "TokyoMachine_Eye": "Tokyo Machine Glasses",
    "FullBody_Hair_WavyMiddlePart2": "Wavy Middle Part Hair (Full Body)", "FullBody_Hair_Emo": "Emo Hair (Full Body)",
    "FullBody_Hair_FlatTopEtched": "Etched Flat Top Hair (Full Body)", "FullBody_Hair_Fonzie": "Fonzie Hair (Full Body)",
    "FullBody_Beard_Close": "Close Beard (Full Body)", "FullBody_Clothes_Hoodie": "Hoodie (Full Body)",
    "FullBody_Clothes_Sneakers": "Sneakers (Full Body)", "FullBody_Clothes_Boots": "Boots (Full Body)",
    "FullBody_Clothes_Shorts": "Shorts (Full Body)", "FullBody_Clothes_LongPants": "Long Pants (Full Body)",
    "FullBody_Lumberjack_Shirt": "Lumberjack Shirt (Full Body)",
    "Shirt_CostumeTank": "Costume Tank Top", "Drumstick_Wrist_INTERNALUSEONLY": "Drumstick",
    "HandMic_Wrist_INTERNALUSEONLY": "Hand Microphone", "Headset_Hat": "Headset",
    "Jersey_Team": "Team Jersey", "Jersey_Team_Emissive": "Team Jersey (Glowing)",
    "WristBand_Team": "Team Wristband", "WristBand_Team_Emissive": "Team Wristband (Glowing)", "PartyBand": "Party Wristband",
    "MiraculousHawkMoth_Shirt": "Hawk Moth Suit", "MiraculousHawkMothMask_Hat": "Hawk Moth Mask",
    "MiraculousHawkMothGlove_Wrist": "Hawk Moth Gloves", "MiraculousLadyBug_Shirt": "Ladybug Suit",
    "MiraculousLadyBugHair_Hair": "Ladybug Hair", "MiraculousLadyBugGlove_Wrist": "Ladybug Gloves",
    "MiraculousLadyBugMask_Eye": "Ladybug Mask", "MiraculousCatNoir_Shirt": "Cat Noir Suit",
    "MiraculousCatNoirEars_Hat": "Cat Noir Ears", "MiraculousCatNoirHair_Hair": "Cat Noir Hair",
    "MiraculousCatNoirGlove_Wrist": "Cat Noir Gloves", "MiraculousCatNoirMask_Eye": "Cat Noir Mask",
    "Neck_FemaleCheerSash": "Cheer Sash", "Neck_MaleCheerSash": "Cheer Sash", "Shirt_Bishop": "Bishop Robe",
    "Wrist_BishopGlove": "Bishop Gloves", "Hair_Bishop": "Bishop Hair", "BankerHat_Hat_Premium": "Banker Hat (Premium)",
    "UGCPulloverHoodie_Shirt": "Custom Pullover Hoodie", "UGCTee_Shirt": "Custom T-Shirt",
    "YellowPoofyDress": "Poofy Dress", "HockeyShirt": "Hockey Shirt", "Default_Unknown_Shirt": "Plain Shirt",
}
# What an item is called when its listed names each describe one print, not the item.
PLAIN_NAMES = {
    "MaleTShirt": "T-Shirt", "TuckedTee_Shirt": "Tucked T-Shirt", "UntuckedTee_Shirt": "Untucked T-Shirt",
    "PulloverHoodie_Shirt": "Pullover Hoodie", "Shirt_Hoodie": "Hoodie", "Neck_MaleCheerSash": "Cheer Sash",
    "HeadScarfMasc_Hat": "Head Scarf", "VigilanteMask_Eye": "Vigilante Mask", "Eye_SciFiVisor_Contest": "Space Visor (Contest)",
}
COLOUR_NAMES = {
    "RecproOrange": "RecPro Orange", "RecproPurple": "RecPro Purple", "WomensHistoryMonth": "Women's History Month",
    "2DContest_Black": "2D Contest, Black", "2DContest_Gold": "2D Contest, Gold", "8BitLogo": "8-Bit Logo",
    "Shirt_2D_Contest_Winner_Green": "2D Contest Winner, Green", "Shirt_Helixx": "Helixx",
    "RECDLC": "Rec Room DLC", "RecRocks": "Rec Rocks", "Emissive_Blue": "Glowing Blue", "Emissive_Red": "Glowing Red",
    "VideoContest_Orange": "Video Contest, Orange",
}


def load(path):
    with open(path, encoding="utf-8-sig") as f:
        return json.load(f)


def tidy(name):
    name = re.sub(r"\s+", " ", (name or "").replace("*", "")).strip()
    return name.replace("FryingPan", "Frying Pan").replace("SummerCamp", "Summer Camp").replace("SciFi", "Sci-Fi").replace("4x Snowman donuts", "Snowman Donuts")


def words(code):
    """"FairyGodfather_Blue" -> "Fairy Godfather Blue"."""
    code = code.strip("() ").replace("_", " ")
    code = re.sub(r"(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])", " ", code)
    return " ".join(w[:1].upper() + w[1:] for w in code.split())


def colour_name(colour):
    if colour in COLOUR_NAMES:
        return COLOUR_NAMES[colour]
    return words(re.sub(r"^(.*_)?(Shirt|Hat|Shoulder|Neck|Wrist|Eye)_", "", colour))


def readable(asset):
    bare = asset.strip("() ")
    if bare in ITEM_NAMES:
        return ITEM_NAMES[bare]
    head, _, rest = bare.partition("_")
    if rest and head.lower() in {s.lower() for s in SLOTS}:
        name = words(rest)
        kind = {"hair": "Hair", "beard": "Beard", "belt": "Belt", "hat": "Hat", "glove": "Gloves"}.get(head.lower())
        return name if not kind or kind.rstrip("s").lower() in name.lower() else f"{name} {kind}"
    return words(bare)


def split_colour(name):
    m = re.fullmatch(r"(.*\S)\s*\(([^()]*)\)", name)
    return (m.group(1), m.group(2)) if m else (name, None)


def skin_name(name):
    """"Laser Shotgun (Laser Shotgun Plaid)" -> "Laser Shotgun (Plaid)"."""
    tool, style = split_colour(name)
    if not style:
        return name
    style = style.removeprefix(tool + " ").replace("PSPLUS", "PS Plus")
    style = re.sub(r"^Host(\d)", r"Host \1", style)
    return f"{tool} ({style[:1].upper()}{style[1:]})"


def round_price(value):
    step = 50 if value >= 100 else 5
    return int(round(value / step) * step)


def listing_key(drop):
    return (drop.get("EquipmentModificationGuid") or drop.get("ConsumableItemDesc") or drop.get("AvatarItemDesc") or "")


def main(static):
    names, prices, rarities = {}, {}, {}

    def read(path, priced):
        for item in load(path).get("StoreItems") or []:
            drop = item.get("GiftDrop") or {}
            key = listing_key(drop)
            if not key or drop.get("IsQuery"):
                continue
            if tidy(drop.get("FriendlyName")):
                names.setdefault(key, tidy(drop["FriendlyName"]))
            rarities.setdefault(key, max(0, drop.get("Rarity") or 0))
            token = [p["Price"] for p in item.get("Prices") or [] if p["CurrencyType"] == TOKENS]
            if priced and token and token[0] > 0:
                prices.setdefault(key, token[0])

    shops = [p for p in glob.glob(os.path.join(static, "storefronts", "sf*.json"))
             if re.fullmatch(r"sf(2|102|103|300|40\d|500|600)\.json", os.path.basename(p))]
    for path in sorted(shops):
        read(path, True)
    read(os.path.join(static, "db", "Watch_EnumValue_3.json"), True)
    for path in sorted(set(glob.glob(os.path.join(static, "storefronts", "sf*.json"))) - set(shops)):
        if not path.endswith("sf3-2025.json"):
            read(path, False)
    for row in load(os.path.join(static, "db", "skins.json")):
        names[row["ModificationGuid"]] = tidy(row["FriendlyName"])
    for row in load(os.path.join(static, "consumables.json")):
        names.setdefault(row["ConsumableItemDesc"], tidy(row["FriendlyName"]))
    free = set()
    for row in load(os.path.join(static, "default-avatar-items.json")):
        free.add(row["AvatarItemDesc"])
        names.setdefault(row["AvatarItemDesc"], tidy(row["FriendlyName"]))
        rarities.setdefault(row["AvatarItemDesc"], max(0, row.get("Rarity") or 0))

    by_item = collections.defaultdict(list)
    for key in names:
        if "," in key:
            by_item[key.split(",")[0]].append(key)

    lookup = load(os.path.join(DATA, "avatar_item_lookup.json"))
    items = lookup["items"]
    starters = {v["item"] for v in lookup["default_unlocked_variants"]}
    variants = load(os.path.join(DATA, "color_variants.json"))["matches"]
    skins = load(os.path.join(DATA, "equipment_skins.json"))["items"]
    foods = load(os.path.join(DATA, "consumables.json"))
    slot = {i["guid"]: i["outfit_type"] for i in items}

    # Middle real price per (drawer, rarity), and per rarity.
    drawer_prices, rarity_prices = collections.defaultdict(list), collections.defaultdict(list)
    for key, price in prices.items():
        if "," in key:
            drawer_prices[slot.get(key.split(",")[0]), rarities[key]].append(price)
            rarity_prices[rarities[key]].append(price)

    def base_name(guid, asset):
        bases = collections.Counter(split_colour(names[k])[0] for k in by_item[guid])
        return bases.most_common(1)[0][0] if bases else readable(asset)

    def clothes_price(guid, key, rarity):
        if key in prices:
            return prices[key], False
        same = [prices[k] for k in by_item[guid] if k in prices and rarities[k] == rarity] \
            or [prices[k] for k in by_item[guid] if k in prices]
        pool = same or drawer_prices.get((slot.get(guid), rarity)) or rarity_prices[rarity]
        return round_price(statistics.median(pool)), True

    out, source = {}, collections.Counter()

    def add(kind, slug, name, price, rarity, estimated, named=True, key=None, guid=None):
        row = {"name": name, "price": price, "rarity": rarity}
        if estimated:
            row["estimated"] = True
        if key in free and guid in starters:
            row["free"] = True
        out[slug] = row
        source[kind, "estimated price" if estimated else "real price"] += 1
        if not named:
            source[kind, "name made from the asset name"] += 1

    def rarity_of(guid, key):
        if key in rarities:
            return rarities[key]
        seen = collections.Counter(rarities[k] for k in by_item[guid] if k in rarities)
        return seen.most_common(1)[0][0] if seen else 0

    for item in items:
        guid, key = item["guid"], item["guid"] + ",,,"
        rarity = rarity_of(guid, key)
        price, estimated = clothes_price(guid, key, rarity)
        add("clothes", f"wardrobe-{guid}", names.get(key) or base_name(guid, item["name"]), price, rarity, estimated,
            key in names or bool(by_item[guid]), key, guid)

    for variant in variants:
        guid, key = variant["item_guid"], variant["descriptor"]
        rarity = rarity_of(guid, key)
        price, estimated = clothes_price(guid, key, rarity)
        plain = PLAIN_NAMES.get(variant["item_name"].strip("() ")) or base_name(guid, variant["item_name"])
        name = names.get(key) or f"{plain} ({colour_name(variant['color'])})"
        add("colour", f"wardrobe-colored-{guid}-{variant['color']}".lower(), name, price, rarity, estimated, key in names, key, guid)

    sold = [prices[s["modification_guid"]] for s in skins if s["modification_guid"] in prices]
    usual, top = round_price(statistics.median(sold)), max(sold)
    for skin in skins:
        guid = skin["modification_guid"]
        name = skin_name(names.get(guid) or skin["display_name"])
        gold = "Gold)" in name
        # Skins without a listing were rewards or came with another product.
        price = prices.get(guid) or (top if gold else usual)
        add("skin", f"equipment-skin:{skin['prefab_name']}:{guid}", name, price, rarities.get(guid, 50 if gold else 30),
            guid not in prices, guid in names)

    family = collections.defaultdict(list)
    for food in foods:
        if food["guid"] in prices:
            family[food["family"]].append(prices[food["guid"]])
    every = [p for group in family.values() for p in group]
    for food in foods:
        guid = food["guid"]
        price = prices.get(guid) or round_price(statistics.median(family[food["family"]] or every))
        add("consumable", food["slug"], names.get(guid) or food["name"], price, rarities.get(guid, 0),
            guid not in prices, guid in names)

    # Permanent hair dyes are sold as avatar items whose id is the hair colour.
    code = open(os.path.join(DATA, "..", "Services", "StoreService.cs"), encoding="utf-8").read()
    for slug, colour in re.findall(r'\("(hairdye-[a-z-]+)", "[^"]+",.*?"([\w-]{22})"\)', code):
        add("hair dye", slug, names[colour], prices[colour], rarities[colour], False)

    with open(os.path.join(DATA, "store_catalog.json"), "w", encoding="utf-8", newline="\n") as f:
        f.write("{\n" + ",\n".join(f" {json.dumps(k)}: {json.dumps(v, ensure_ascii=False)}" for k, v in sorted(out.items())) + "\n}\n")
    for key, count in sorted(source.items()):
        print(*key, count)
    return out


if __name__ == "__main__":
    main(sys.argv[1])
