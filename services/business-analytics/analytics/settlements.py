"""Match stated buyer localities to public KATOTTG settlement centres offline."""
import csv
import gzip
import re
from collections import defaultdict
from functools import lru_cache
from pathlib import Path
from typing import NamedTuple


class Place(NamedTuple):
    region: str
    code: str
    kind: str
    name: str
    x: float | None
    y: float | None


# Common Russian and legacy city spellings mapped to canonical KATOTTG Ukrainian names.
CITY_ALIASES: dict[str, str] = {
    "киев": "київ",
    "одесса": "одеса",
    "харьков": "харків",
    "днепр": "дніпро",
    "днепропетровск": "дніпро",
    "львов": "львів",
    "запорожье": "запоріжжя",
    "николаев": "миколаїв",
    "ровно": "рівне",
    "винница": "вінниця",
    "житомир": "житомир",
    "чернигов": "чернігів",
    "черновцы": "чернівці",
    "черкассы": "черкаси",
    "тернополь": "тернопіль",
    "ужгород": "ужгород",
    "хмельницкий": "хмельницький",
    "кропивницкий": "кропивницький",
    "кировоград": "кропивницький",
    "ивано-франковск": "івано-франківськ",
    "кривой рог": "кривий ріг",
    "белая церковь": "біла церква",
    "ирпень": "ірпінь",
    "бровары": "бровари",
    "борисполь": "бориспіль",
    "вышгород": "вишгород",
    "васильков": "васильків",
    "фастов": "фастів",
    "обухов": "обухів",
    "переяслав-хмельницкий": "переяслав",
    "кременчуг": "кременчук",
    "мариуполь": "маріуполь",
    "мелитополь": "мелітополь",
    "бердянск": "бердянськ",
    "каменское": "кам'янське",
    "никополь": "нікополь",
    "павлоград": "павлоград",
    "краматорск": "краматорськ",
    "славянск": "слов'янськ",
    "дрогобыч": "дрогобич",
    "коломыя": "коломия",
    "каменец-подольский": "кам'янець-подільський",
    "черноморск": "чорноморськ",
    "измаил": "ізмаїл",
    "белгород-днестровский": "білгород-дністровський",
    "луцк": "луцьк",
    "нежин": "ніжин",
    "бердичев": "бердичів",
    "новоград-волынский": "звягель",
    "симферополь": "сімферополь",
    "феодосия": "феодосія",
    "евпатория": "євпаторія",
    "керчь": "керч",
    "донецк": "донецьк",
    "луганск": "луганськ",
    "вишневое": "вишневе",
    "софиевская борщаговка": "софіївська борщагівка",
    "петропавловская борщаговка": "петропавлівська борщагівка",
    "белогородка": "білогородка",
    "чабаны": "чабани",
    "гатное": "гатне",
    "коцюбинское": "коцюбинське",
    "калиновка": "калинівка",
    "украинка": "українка",
    "яготин": "яготин",
    "миргород": "миргород",
    "лубны": "лубни",
    "александрия": "олександрія",
    "смела": "сміла",
    "канев": "канів",
    "энергодар": "енергодар",
    "вознесенск": "вознесенськ",
    "первомайск": "первомайськ",
    "южноукраинск": "південноукраїнськ",
    "южный": "південне",
    "калуш": "калуш",
    "стрий": "стрий",
    "червоноград": "шептицький",
    "нововолынск": "нововолинськ",
    "владимир-волынский": "володимир",
    "дубно": "дубно",
    "сарны": "сарни",
    "славута": "славута",
    "шепетовка": "шепетівка",
    "староконстантинов": "старокостянтинів",
    "могилев-подольский": "могилів-подільський",
    "жмеринка": "жмеринка",
    "хмельник": "хмільник",
    "гайсин": "гайсин",
    "ахтырка": "охтирка",
    "глухов": "глухів",
    "ромны": "ромни",
    "чугуев": "чугуїв",
    "изюм": "ізюм",
    "лозовая": "лозова",
    "купянск": "куп'янськ",
    "новая каховка": "нова каховка",
    "геническ": "генічеськ",
    "скадовск": "скадовськ",
}


# Extract locality fragments in PostgreSQL. House numbers, street addresses
# and delivery contact fields are never returned to the report.
def address_fields(column):
    name = r"[а-яА-ЯёЁіІїЇєЄґҐ’''ʼ -]{2,60}"
    # Street separators and a leading postal code occur in legacy text addresses.
    # Only the locality capture group is projected out of PostgreSQL.
    street = r"(?:[Вв]ул\.|[Вв]улиця|[Уу]л\.|[Уу]лица|[Пп]ров\.|[Пп]ровулок|[Пп]ер\.|[Пп]ереулок|[Пп]росп\.|[Пп]роспект|[Бб]ул\.)"
    end = rf"(?:[,;]|[[:space:]]+{street}|$)"
    # A bare name followed by a house number is a street written without "вул.", not a settlement:
    # "Садова, 12" must not become the village of Садова. A five-digit postal code is not a house number.
    bare_end = rf"(?:[,;](?![[:space:]]*[0-9]{{1,4}}(?:[^0-9]|$))|[[:space:]]+{street}|$)"
    prefixed = (
        r"(?:[Мм]\.|[Мм] |[Гг]\.|[Гг] |[Сс]\.|[Сс] |"
        r"[Мм]істо |[Гг]ород |[Сс]ело |[Сс]елище |[Пп]ос\.? |[Сс][Мм][Тт]\.? |[Пп][Гг][Тт]\.? )"
    )
    city = rf"""coalesce(
      substring({column} COLLATE "C" from '(?:^|[,;[:space:]])({prefixed}[[:space:]]*{name}){end}'),
      substring({column} COLLATE "C" from '(?:^|[,;])[[:space:]]*([А-ЯЁІЇЄҐ]{name})[,;][[:space:]]*{street}'),
      substring({column} COLLATE "C" from '^[[:space:]]*(?:[0-9]{{5}}[,;[:space:]]+)?([А-ЯЁІЇЄҐ][а-яА-ЯёЁіІїЇєЄґҐ’''ʼ -]{{1,48}}){bare_end}'))"""
    region = rf"""substring({column} COLLATE "C" from '([а-яА-ЯёЁіІїЇєЄґҐ-]+)[[:space:]]+[Оо]бл(?:асть|\.)?(?:[,;[:space:]]|$)')"""
    return city, region


def normalize(value):
    return " ".join((value or "").casefold().replace("’", "'").replace("ʼ", "'").replace("ё", "е").split())


@lru_cache(maxsize=1)
def directory():
    by_name, by_code = defaultdict(list), {}
    with gzip.open(Path(__file__).parent / "data/settlements.csv.gz", "rt", encoding="utf8") as data:
        for region, code, kind, name, x, y in csv.reader(data):
            place = Place(region, code, "M" if kind == "K" else kind, name,
                          float(x) if x else None, float(y) if y else None)
            by_name[normalize(name)].append(place)
            by_code[code] = place
    return by_name, by_code


PREFIX = re.compile(
    r"^(місто\s+|город\s+|м\.\s*|м\s+|г\.\s*|г\s+|село\s+|с\.\s*|с\s+|"
    r"селище міського типу\s+|поселок городского типа\s+|селище\s+|поселок\s+|пос\.\s*|смт\.?\s+|пгт\.?\s+|с-ще\s+)"
)


@lru_cache(maxsize=4096)
def resolve(region, raw_city, allow_infer):
    value = normalize(raw_city)
    if not value or len(value) > 140:
        return region, None
    names, codes = directory()
    kind = None
    if match := PREFIX.match(value):
        prefix = match.group().strip()
        kind = "M" if prefix in ("м.", "м", "місто", "г.", "г", "город") else "C" if prefix in ("с.", "с", "село") else "X"
        value = value[match.end():].strip()
    elif value in ("україна", "украина", "ukraine"):
        return region, None
    # Carrier names can include a parenthetical district. A name collision
    # inside the region still needs a type or a register code.
    value = re.sub(r"\s+\([^()]+\)$", "", value)
    value = CITY_ALIASES.get(value, value)
    candidates = [codes[value.upper()]] if value.upper() in codes else names.get(value, ())
    if kind:
        candidates = [p for p in candidates if p.kind == kind]
    if region:
        # Carrier directories commonly put the two special cities under their
        # surrounding regions. A settlement with the same name elsewhere keeps its region.
        if region == "32" and value == "київ" and kind != "C":
            region = "30"
        elif region == "43" and value == "севастополь" and kind != "C":
            region = "40"
        candidates = [p for p in candidates if p.region == region]
    elif not allow_infer:
        return None, None
    if len(candidates) == 1:
        place = candidates[0]
        return place.region, place if place.x is not None and place.y is not None else None
    if candidates and len({p.region for p in candidates}) == 1:
        region = candidates[0].region
    return region, None
