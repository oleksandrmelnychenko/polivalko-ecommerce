"""Algorithmic multilingual search engine and Ukrainian collation utilities.

Supports Ukrainian, Russian, and English product/catalog/ERP search with:
- NFKC, apostrophe/dash, Cyrillic orthographic, decimal, fraction, dimension, and glued-unit normalization
- Bidirectional Cyrillic <-> Latin homoglyph folding
- Ukrainian/Russian <-> Latin phonetic transliteration
- Per-token bidirectional QWERTY <-> ЙЦУКЕН (UK & RU) keyboard layout recovery
- Compact code normalization (PV-123 <-> pv123, dntrade-code:123 <-> 123)
- Irrigation/garden brand and domain synonyms + lightweight Slavic stemming
- Bounded Damerau-Levenshtein fuzzy matching (including first-letter typo/swap)
- Multi-token weighted analytical relevance scoring
- Proper Ukrainian collation sort key (а б в г ґ д е є ж з и і ї й к л м н о п р с т у ф х ц ч ш щ ь ю я)
- Recursive category hierarchy tree builder
"""

from __future__ import annotations

import re
import unicodedata
from collections import defaultdict
from collections.abc import Callable, Iterable, Mapping, Sequence
from dataclasses import dataclass, field
from decimal import Decimal, InvalidOperation
from functools import lru_cache
from typing import Any

# ---------------------------------------------------------------------------
# Ukrainian collation order
# ---------------------------------------------------------------------------
# Exact Ukrainian alphabet:
# а б в г ґ д е є ж з и і ї й к л м н о п р с т у ф х ц ч ш щ ь ю я
# Russian-only letters (ё, э, ы, ъ) are placed right beside their Ukrainian
# counterparts so mixed UK/RU lists remain natural and deterministic.
_UK_ALPHABET_RANKS: dict[str, int] = {
    "а": 100,
    "б": 102,
    "в": 104,
    "г": 106,
    "ґ": 108,
    "д": 110,
    "е": 112,
    "ё": 113,
    "є": 114,
    "э": 115,
    "ж": 116,
    "з": 118,
    "и": 120,
    "ы": 121,
    "і": 122,
    "ї": 124,
    "й": 126,
    "к": 128,
    "л": 130,
    "м": 132,
    "н": 134,
    "о": 136,
    "п": 138,
    "р": 140,
    "с": 142,
    "т": 144,
    "у": 146,
    "ф": 148,
    "х": 150,
    "ц": 152,
    "ч": 154,
    "ш": 156,
    "щ": 158,
    "ь": 160,
    "ъ": 161,
    "ю": 162,
    "я": 164,
}
for _idx, _ch in enumerate("abcdefghijklmnopqrstuvwxyz"):
    _UK_ALPHABET_RANKS[_ch] = 200 + _idx

_NATURAL_CHUNK_RE = re.compile(r"(\d+)")


def _char_rank(ch: str) -> int:
    rank = _UK_ALPHABET_RANKS.get(ch)
    if rank is not None:
        return rank
    if ch.isspace():
        return 1
    if ch in "-_./'\"()[]":
        return 10 + ord(ch) % 80
    return 1000 + ord(ch)


_MAX_CACHE_TEXT_LEN = 256
_MAX_CATEGORY_DEPTH = 32
_MAX_CATEGORY_DESCENDANTS = 2000


def _compute_uk_sort_key(raw: str) -> tuple:
    folded = unicodedata.normalize("NFKC", raw).strip().casefold()
    chunks: list[tuple] = []
    for part in _NATURAL_CHUNK_RE.split(folded):
        if not part:
            continue
        if part.isascii() and part.isdigit():
            chunks.append((0, int(part), len(part)))
        else:
            chunks.append((1, tuple(_char_rank(ch) for ch in part)))
    return (tuple(chunks), folded, raw)


@lru_cache(maxsize=65536)
def _uk_sort_key_str(raw: str) -> tuple:
    return _compute_uk_sort_key(raw)


def uk_sort_key(text: Any) -> tuple:
    """Return a None-safe, case-insensitive, numeric-friendly Ukrainian collation key."""
    if text is None:
        raw = ""
    elif isinstance(text, str):
        raw = text
    else:
        raw = str(text)
    if len(raw) > _MAX_CACHE_TEXT_LEN:
        return _compute_uk_sort_key(raw)
    return _uk_sort_key_str(raw)


# ---------------------------------------------------------------------------
# Text normalization
# ---------------------------------------------------------------------------
_FRACTIONS: dict[str, str] = {
    "½": "1/2",
    "¼": "1/4",
    "¾": "3/4",
    "⅓": "1/3",
    "⅔": "2/3",
    "⅕": "1/5",
    "⅖": "2/5",
    "⅗": "3/5",
    "⅘": "4/5",
    "⅙": "1/6",
    "⅚": "5/6",
    "⅛": "1/8",
    "⅜": "3/8",
    "⅝": "5/8",
    "⅞": "7/8",
}
_FRACTION_RE = re.compile("[" + "".join(_FRACTIONS) + "]")
_DIGIT_FRACTION_RE = re.compile(r"(\d)([" + "".join(_FRACTIONS) + r"])")

_CHAR_TRANSLATE = str.maketrans(
    {
        "’": "'",
        "ʼ": "'",
        "`": "'",
        "ʻ": "'",
        "ʽ": "'",
        "′": "'",
        "‘": "'",
        "‛": "'",
        "—": "-",
        "–": "-",
        "−": "-",
        "‑": "-",
        "‒": "-",
        "―": "-",
        "«": '"',
        "»": '"',
        "“": '"',
        "”": '"',
        "„": '"',
        "‟": '"',
        "″": '"',
        "⁄": "/",
        "ё": "е",
        "э": "е",
        "ы": "и",
        "ъ": "",
        "ґ": "г",
    }
)

_DECIMAL_COMMA_RE = re.compile(r"(\d),(\d)")
_DIM_SEP_RE = re.compile(r"(\d)\s*[×*хx]\s*(\d)")
_HAS_DIGIT_RE = re.compile(r"\d")
_WHITESPACE_RE = re.compile(r"\s+")

_UNIT_NORM_MAP: dict[str, str] = {
    "мм": "mm",
    "mm": "mm",
    "см": "cm",
    "cm": "cm",
    "км": "km",
    "km": "km",
    "кг": "kg",
    "kg": "kg",
    "л/год": "l/h",
    "л/ч": "l/h",
    "l/h": "l/h",
    "мл": "ml",
    "ml": "ml",
    "мг": "mg",
    "mg": "mg",
    "гр": "g",
    "г": "g",
    "g": "g",
    "л": "l",
    "l": "l",
    "м": "m",
    "m": "m",
    "шт": "шт",
    "pcs": "шт",
    "бар": "bar",
    "bar": "bar",
    "атм": "atm",
    "atm": "atm",
    "вт": "w",
    "w": "w",
}

# Single combined unit normalization regex (possessive quantifiers prevent O(N^2) backtracking on digit runs;
# longer units before 1-letter units; м/m preserves м²/м³/м.п.)
_UNIT_COMBINED_RE = re.compile(
    r"(?<!\d)(\d++(?:\.\d++)?)\s*+(?:"
    r"(л/год|л/ч|l/h|мм|mm|см|cm|км|km|кг|kg|мл|ml|мг|mg|гр|г|g|л|l|шт|pcs|бар|bar|атм|atm|вт|w)(?![a-zа-яіїєґ0-9])"
    r"|(м|m)(?![a-zа-яіїєґ0-9²³.])"
    r")"
)


def _replace_unit(match: re.Match[str]) -> str:
    return match.group(1) + _UNIT_NORM_MAP[match.group(2) or match.group(3)]


_UNIT_TOKEN_RE = re.compile(r"^(\d+(?:\.\d+)?)(mm|cm|m|km|mg|g|kg|ml|l/h|l|шт|bar|atm|w)$")


def normalize_text(s: Any) -> str:
    """Normalize text for search: None-safe, NFKC, lowercase, apostrophes/dashes,
    Cyrillic fold (ё/э->е, ы->и, ъ->'', ґ->г), decimal commas, fractions,
    dimensions (×/*/х -> x), and glued units (25 мм -> 25mm, 1,5 кг -> 1.5kg, 500 мл -> 500ml).
    """
    if s is None:
        return ""
    text = s if isinstance(s, str) else str(s)
    if not text:
        return ""
    if text.isascii():
        text = text.strip().lower()
        if "`" in text:
            text = text.replace("`", "'")
    else:
        # Replace Unicode vulgar fractions BEFORE NFKC (NFKC emits U+2044 fraction slash).
        if _FRACTION_RE.search(text):
            text = _DIGIT_FRACTION_RE.sub(lambda m: f"{m.group(1)} {_FRACTIONS[m.group(2)]}", text)
            text = _FRACTION_RE.sub(lambda m: _FRACTIONS[m.group(0)], text)
        text = unicodedata.normalize("NFKC", text).strip().casefold()
        text = text.translate(_CHAR_TRANSLATE)
    if _HAS_DIGIT_RE.search(text):
        if "," in text:
            text = _DECIMAL_COMMA_RE.sub(r"\1.\2", text)
        # Apply twice to normalize chained dimensions like 20 × 30 × 40 -> 20x30x40.
        text = _DIM_SEP_RE.sub(r"\1x\2", text)
        text = _DIM_SEP_RE.sub(r"\1x\2", text)
        text = _UNIT_COMBINED_RE.sub(_replace_unit, text)
    return " ".join(text.split())


def _format_decimal(value: Decimal) -> str:
    normalized = value.normalize()
    text = format(normalized, "f")
    if "." in text:
        text = text.rstrip("0").rstrip(".")
    return text or "0"


def _unit_equivalents(token: str) -> tuple[set[str], str | None]:
    """Return (equivalent unit tokens, bare numeric part if unit-suffixed)."""
    match = _UNIT_TOKEN_RE.match(token)
    if not match:
        return set(), None
    raw_num, unit = match.group(1), match.group(2)
    try:
        val = Decimal(raw_num)
    except InvalidOperation:
        return set(), raw_num
    equivs: set[str] = {f"{_format_decimal(val)}{unit}"}
    if unit == "ml":
        equivs.add(f"{_format_decimal(val / Decimal(1000))}l")
    elif unit == "l":
        equivs.add(f"{_format_decimal(val * Decimal(1000))}ml")
    elif unit == "g":
        equivs.add(f"{_format_decimal(val / Decimal(1000))}kg")
    elif unit == "kg":
        equivs.add(f"{_format_decimal(val * Decimal(1000))}g")
    elif unit == "mm":
        equivs.add(f"{_format_decimal(val / Decimal(10))}cm")
    elif unit == "cm":
        equivs.add(f"{_format_decimal(val * Decimal(10))}mm")
        equivs.add(f"{_format_decimal(val / Decimal(100))}m")
    elif unit == "m":
        equivs.add(f"{_format_decimal(val * Decimal(100))}cm")
    return equivs, _format_decimal(val)


# ---------------------------------------------------------------------------
# Homoglyphs, Transliteration, Keyboard Layout, Compact Codes
# ---------------------------------------------------------------------------
# Bidirectional Cyrillic <-> Latin visual lookalikes folded to one canonical form
_HOMOGLYPH_TO_LAT = str.maketrans(
    {
        "а": "a",
        "в": "b",
        "е": "e",
        "є": "e",
        "і": "i",
        "ї": "i",
        "к": "k",
        "м": "m",
        "н": "h",
        "о": "o",
        "р": "p",
        "с": "c",
        "т": "t",
        "х": "x",
        "у": "y",
    }
)
_HOMOGLYPH_TO_CYR = str.maketrans(
    {
        "a": "а",
        "b": "в",
        "e": "е",
        "i": "і",
        "k": "к",
        "m": "м",
        "h": "н",
        "o": "о",
        "p": "р",
        "c": "с",
        "t": "т",
        "x": "х",
        "y": "у",
    }
)


def fold_homoglyphs(text: str) -> str:
    """Fold Cyrillic/Latin homoglyphs (авеікмнорстху <-> abeikmhopctxy) to a shared representation."""
    return normalize_text(text).translate(_HOMOGLYPH_TO_LAT)


def homoglyph_to_cyr(text: str) -> str:
    """Convert Latin visual lookalikes to Cyrillic (e.g. C -> С, P -> Р, O -> О)."""
    return normalize_text(text).translate(_HOMOGLYPH_TO_CYR)


_COMPACT_STRIP_RE = re.compile(r"[^a-z0-9а-яіїєґ]+")


def _compact_code_norm(norm: str) -> str:
    if not norm:
        return ""
    return _COMPACT_STRIP_RE.sub("", norm).translate(_HOMOGLYPH_TO_LAT)


def compact_code(text: Any) -> str:
    """Strip separators and fold homoglyphs for SKU/code/ID comparison (PV-123 <-> pv123)."""
    return _compact_code_norm(normalize_text(text))


def _extract_code_variants_norm(norm: str) -> set[str]:
    if not norm:
        return set()
    variants: set[str] = set()
    comp = _compact_code_norm(norm)
    if comp:
        variants.add(comp)
    # Handle prefixed IDs like "dntrade-code:123" or "manual:abc"
    if ":" in norm:
        tail = norm.rsplit(":", 1)[-1]
        tail_comp = _compact_code_norm(tail)
        if tail_comp:
            variants.add(tail_comp)
    return variants


def _extract_code_variants(text: Any) -> set[str]:
    return _extract_code_variants_norm(normalize_text(text))


# UK/RU Cyrillic -> Latin phonetic transliteration
_CYR_TO_LAT_MAP: dict[str, str] = {
    "а": "a",
    "б": "b",
    "в": "v",
    "г": "h",
    "ґ": "g",
    "д": "d",
    "е": "e",
    "ё": "e",
    "є": "ye",
    "э": "e",
    "ж": "zh",
    "з": "z",
    "и": "y",
    "ы": "y",
    "і": "i",
    "ї": "yi",
    "й": "y",
    "к": "k",
    "л": "l",
    "м": "m",
    "н": "n",
    "о": "o",
    "п": "p",
    "р": "r",
    "с": "s",
    "т": "t",
    "у": "u",
    "ф": "f",
    "х": "kh",
    "ц": "ts",
    "ч": "ch",
    "ш": "sh",
    "щ": "shch",
    "ь": "",
    "ъ": "",
    "ю": "yu",
    "я": "ya",
    "'": "",
}

_LAT_TO_CYR_DIGRAPHS: tuple[tuple[str, str], ...] = (
    ("shch", "щ"),
    ("sch", "щ"),
    ("zh", "ж"),
    ("kh", "х"),
    ("ts", "ц"),
    ("ch", "ч"),
    ("sh", "ш"),
    ("yu", "ю"),
    ("ju", "ю"),
    ("ya", "я"),
    ("ja", "я"),
    ("ye", "є"),
    ("je", "є"),
    ("yi", "ї"),
    ("ji", "ї"),
    ("ph", "ф"),
)
_LAT_TO_CYR_CHARS: dict[str, str] = {
    "a": "а",
    "b": "б",
    "c": "к",
    "d": "д",
    "e": "е",
    "f": "ф",
    "g": "г",
    "h": "г",
    "i": "і",
    "j": "й",
    "k": "к",
    "l": "л",
    "m": "м",
    "n": "н",
    "o": "о",
    "p": "п",
    "q": "к",
    "r": "р",
    "s": "с",
    "t": "т",
    "u": "у",
    "v": "в",
    "w": "в",
    "x": "кс",
    "y": "и",
    "z": "з",
}


_CYR_TO_LAT_TABLE = str.maketrans(_CYR_TO_LAT_MAP)


def _cyr_to_lat_norm(norm: str) -> str:
    return norm.translate(_CYR_TO_LAT_TABLE)


def cyr_to_lat(text: str) -> str:
    """Transliterate Ukrainian/Russian Cyrillic text to Latin."""
    return _cyr_to_lat_norm(normalize_text(text))


def lat_to_cyr(text: str) -> str:
    """Transliterate Latin text to Ukrainian Cyrillic."""
    norm = normalize_text(text)
    out: list[str] = []
    i = 0
    length = len(norm)
    while i < length:
        matched = False
        for src, dst in _LAT_TO_CYR_DIGRAPHS:
            if norm.startswith(src, i):
                out.append(dst)
                i += len(src)
                matched = True
                break
        if not matched:
            out.append(_LAT_TO_CYR_CHARS.get(norm[i], norm[i]))
            i += 1
    return "".join(out)


@lru_cache(maxsize=32768)
def _phonetic_key_norm(norm: str) -> str:
    lat = _cyr_to_lat_norm(norm)
    # Unify common cross-language phonetic variations (h/g/kh, i/y/j, c/k, w/v, doubles)
    lat = lat.replace("shch", "sh").replace("sch", "sh").replace("kh", "h").replace("ph", "f")
    lat = lat.replace("ck", "k").replace("qu", "k").replace("w", "v")
    lat = lat.replace("ee", "i").replace("ea", "i").replace("oo", "u")
    lat = lat.replace("g", "h").replace("c", "k").replace("q", "k")
    lat = lat.replace("y", "i").replace("j", "i")
    # Collapse repeated adjacent letters (irritec -> iritek, cellfast -> selfast)
    collapsed: list[str] = []
    for ch in lat:
        if ch.isalnum() and (not collapsed or collapsed[-1] != ch):
            collapsed.append(ch)
    return "".join(collapsed)


def phonetic_key(text: str) -> str:
    """Canonical phonetic Latin key unifying UK/RU Cyrillic and English/Latin spellings."""
    return _phonetic_key_norm(normalize_text(text))


# Ukrainian/Russian cross-language Cyrillic fold (і/ї -> и, є -> е, ґ -> г, no apostrophes)
_CYR_CROSS_FOLD = str.maketrans(
    {
        "і": "и",
        "ї": "и",
        "є": "е",
        "ґ": "г",
        "ё": "е",
        "э": "е",
        "ы": "и",
        "ъ": "",
        "ь": "",
        "'": "",
    }
)


def fold_cyrillic(text: str) -> str:
    return text.translate(_CYR_CROSS_FOLD)


# Bidirectional QWERTY <-> ЙЦУКЕН (UK and RU) keyboard layout tables
_QWERTY_TO_UK = str.maketrans(
    "qwertyuiop[]asdfghjkl;'zxcvbnm,.`",
    "йцукенгшщзхїфівапролджєячсмитьбю'",
)
_QWERTY_TO_RU = str.maketrans(
    "qwertyuiop[]asdfghjkl;'zxcvbnm,.`",
    "йцукенгшщзхъфывапролджэячсмитьбюё",
)
_CYR_TO_QWERTY = str.maketrans(
    {
        "й": "q",
        "ц": "w",
        "у": "e",
        "к": "r",
        "е": "t",
        "н": "y",
        "г": "u",
        "ґ": "u",
        "ш": "i",
        "щ": "o",
        "з": "p",
        "х": "[",
        "ї": "]",
        "ъ": "]",
        "ф": "a",
        "і": "s",
        "ы": "s",
        "в": "d",
        "а": "f",
        "п": "g",
        "р": "h",
        "о": "j",
        "л": "k",
        "д": "l",
        "ж": ";",
        "є": "'",
        "э": "'",
        "я": "z",
        "ч": "x",
        "с": "c",
        "м": "v",
        "и": "b",
        "т": "n",
        "ь": "m",
        "б": ",",
        "ю": ".",
        "ё": "`",
    }
)


def flip_layout_to_cyr(token: str) -> list[str]:
    """Convert a QWERTY-typed token to Ukrainian and Russian ЙЦУКЕН forms."""
    low = token.casefold().replace("’", "'").replace("ʼ", "'")
    if not any("a" <= ch <= "z" for ch in low):
        return []
    out: list[str] = []
    uk = normalize_text(low.translate(_QWERTY_TO_UK))
    if uk and uk != normalize_text(low):
        out.append(uk)
    ru = normalize_text(low.translate(_QWERTY_TO_RU))
    if ru and ru not in out and ru != normalize_text(low):
        out.append(ru)
    return out


def flip_layout_to_lat(token: str) -> str | None:
    """Convert a Cyrillic ЙЦУКЕН-typed token to QWERTY Latin."""
    low = token.casefold()
    if not any("а" <= ch <= "я" or ch in "іїєґёыэъ" for ch in low):
        return None
    lat = normalize_text(low.translate(_CYR_TO_QWERTY))
    return lat if lat and lat != normalize_text(low) else None


# ---------------------------------------------------------------------------
# Stemming & Domain Synonyms
# ---------------------------------------------------------------------------
_SLAVIC_SUFFIXES: tuple[str, ...] = (
    "ами",
    "ями",
    "ого",
    "его",
    "ому",
    "ему",
    "ими",
    "іми",
    "иїв",
    "ою",
    "ею",
    "єю",
    "ів",
    "їв",
    "ов",
    "ев",
    "ей",
    "ам",
    "ям",
    "ах",
    "ях",
    "ом",
    "ем",
    "єм",
    "ий",
    "ій",
    "ой",
    "ая",
    "яя",
    "ое",
    "ее",
    "ие",
    "іє",
    "их",
    "іх",
    "им",
    "ім",
    "и",
    "і",
    "ї",
    "а",
    "я",
    "у",
    "ю",
    "о",
    "е",
    "є",
    "ь",
)


_SLAVIC_3: frozenset[str] = frozenset(s for s in _SLAVIC_SUFFIXES if len(s) == 3)
_SLAVIC_2: frozenset[str] = frozenset(s for s in _SLAVIC_SUFFIXES if len(s) == 2)
_SLAVIC_1: frozenset[str] = frozenset(s for s in _SLAVIC_SUFFIXES if len(s) == 1)


@lru_cache(maxsize=32768)
def stem_token(token: str) -> str:
    """Lightweight UK/RU/EN stemmer preserving short roots (min stem len 3)."""
    t = token.replace("'", "") if "'" in token else token
    n = len(t)
    if n <= 3 or t.isdigit():
        return t
    if t.isascii():
        if t.isalpha():
            if n > 5 and t.endswith("ies"):
                return t[:-3] + "y"
            if n > 4 and t.endswith("es"):
                return t[:-2]
            if n > 3 and t.endswith("s") and not t.endswith("ss"):
                return t[:-1]
        return t
    if any("а" <= ch <= "я" or ch in "іїєґ" for ch in t):
        if n >= 6 and t[-3:] in _SLAVIC_3:
            return t[:-3]
        if n >= 5 and t[-2:] in _SLAVIC_2:
            return t[:-2]
        if n >= 4 and t[-1] in _SLAVIC_1:
            return t[:-1]
    return t


_SYNONYM_GROUPS: tuple[tuple[str, ...], ...] = (
    # Brands
    ("hunter", "хантер"),
    ("gardena", "гардена"),
    ("rainbird", "rain bird", "рейнберд", "рейн берд", "рейнбирд", "рейнбірд", "рейн бірд"),
    ("irritec", "іррітек", "ірітек", "ирритек", "иритек"),
    ("unidelta", "юнідельта", "унідельта", "унидельта", "юнидельта"),
    ("toro", "торо"),
    ("orbit", "орбіт", "орбит"),
    ("krain", "k-rain", "к-рейн", "крейн", "к рейн"),
    ("claber", "клабер"),
    ("cellfast", "селфаст", "селлфаст", "целфаст"),
    ("bradas", "брадас"),
    ("pedrollo", "педролло", "педроло"),
    ("grundfos", "грундфос"),
    ("wilo", "віло", "вило"),
    ("valrom", "валром"),
    ("santehplast", "сантехпласт"),
    ("presto", "престо"),
    # Irrigation & garden domain terms (UK <-> RU <-> EN)
    ("трійник", "тройник", "трийник", "tee"),
    ("коліно", "колено", "колино", "відвід", "отвод", "уголок", "кутник", "elbow"),
    ("кульовий", "шаровый", "шаровий", "кулевий", "ball"),
    ("крапельний", "капельный", "краплинний", "капельний", "drip"),
    ("стрічка", "лента", "стричка", "tape"),
    ("дощувач", "дождеватель", "дощувальник", "спринклер", "зрошувач", "ороситель", "sprinkler"),
    ("фільтр", "фильтр", "филтр", "filter"),
    ("шланг", "hose"),
    ("насос", "помпа", "pump"),
    ("насіння", "семена", "насиння", "seeds"),
    ("добриво", "удобрение", "добрива", "удобрения", "fertilizer"),
    ("грунт", "ґрунт", "субстрат", "торф", "земля", "soil"),
    ("клапан", "соленоїд", "соленоид", "вентиль", "valve"),
    ("кран", "вентиль", "tap", "faucet"),
    ("контролер", "контроллер", "таймер", "програматор", "программатор", "controller", "timer"),
    ("труба", "трубка", "pipe", "tube"),
    ("муфта", "фітинг", "фитинг", "перехідник", "переходник", "ніпель", "ниппель", "coupling", "fitting"),
    ("горщик", "горшок", "кашпо", "вазон", "pot"),
    ("датчик", "сенсор", "sensor"),
    ("редуктор", "регулятор", "regulator"),
    ("форсунка", "сопло", "насадка", "nozzle"),
    ("ротор", "роторний", "роторный", "rotor"),
    ("спрей", "веерный", "віяловий", "spray"),
    ("полив", "зрошення", "орошение", "irrigation"),
    ("заглушка", "пробка", "plug", "cap"),
    ("хомут", "сідло", "седло", "врізка", "врезка", "clamp", "saddle"),
    ("крапельниця", "капельница", "емітер", "эмиттер", "dripper", "emitter"),
    ("розпилювач", "распылитель", "обприскувач", "опрыскиватель", "sprayer"),
    ("конектор", "коннектор", "адаптер", "штуцер", "connector", "adapter"),
    ("різьба", "резьба", "thread"),
)

# Maps normalized token / folded stem / compact phrase -> set of synonym group IDs
_SYNONYM_INDEX: dict[str, set[int]] = defaultdict(set)
_MULTIWORD_SYNONYMS: dict[tuple[str, str], str] = {}

for _gid, _group in enumerate(_SYNONYM_GROUPS):
    for _term in _group:
        _norm = normalize_text(_term)
        _parts = _norm.split()
        if len(_parts) == 2:
            _joined = _parts[0] + _parts[1]
            _MULTIWORD_SYNONYMS[(_parts[0], _parts[1])] = _joined
            _SYNONYM_INDEX[_joined].add(_gid)
            _SYNONYM_INDEX[fold_cyrillic(_joined)].add(_gid)
        else:
            _clean = _norm.replace("-", "")
            for _v in (_norm, _clean, fold_cyrillic(_norm), stem_token(_norm), fold_cyrillic(stem_token(_norm))):
                if _v:
                    _SYNONYM_INDEX[_v].add(_gid)


def synonym_groups_for(token: str) -> set[int]:
    """Return synonym group IDs matching a normalized token."""
    out: set[int] = set()
    for variant in (token, token.replace("-", ""), fold_cyrillic(token), stem_token(token), fold_cyrillic(stem_token(token))):
        if variant in _SYNONYM_INDEX:
            out.update(_SYNONYM_INDEX[variant])
    return out


# ---------------------------------------------------------------------------
# Bounded Damerau-Levenshtein (OSA) Distance
# ---------------------------------------------------------------------------
def damerau_levenshtein_bounded(a: str, b: str, max_dist: int) -> int | None:
    """Return Damerau-Levenshtein distance if <= max_dist, else None."""
    if a == b:
        return 0
    la, lb = len(a), len(b)
    if abs(la - lb) > max_dist:
        return None
    if max_dist <= 0:
        return None
    if la == 0:
        return lb if lb <= max_dist else None
    if lb == 0:
        return la if la <= max_dist else None

    # Optimal String Alignment with early row-minimum abort
    prev2: list[int] | None = None
    prev = list(range(lb + 1))
    for i in range(1, la + 1):
        ca = a[i - 1]
        curr = [i] + [max_dist + 1] * lb
        row_min = i
        j_start = max(1, i - max_dist)
        j_end = min(lb, i + max_dist)
        for j in range(j_start, j_end + 1):
            cb = b[j - 1]
            cost = 0 if ca == cb else 1
            val = min(
                prev[j] + 1,      # deletion
                curr[j - 1] + 1,  # insertion
                prev[j - 1] + cost,  # substitution
            )
            if prev2 is not None and i > 1 and j > 1 and ca == b[j - 2] and a[i - 2] == cb:
                trans = prev2[j - 2] + 1
                if trans < val:
                    val = trans
            curr[j] = val
            if val < row_min:
                row_min = val
        if row_min > max_dist:
            return None
        prev2 = prev
        prev = curr
    return prev[lb] if prev[lb] <= max_dist else None


def _fuzzy_budget(length: int) -> int:
    if length <= 3:
        return 0
    if length <= 6:
        return 1
    return 2


# ---------------------------------------------------------------------------
# Tokenization & Query Preparation
# ---------------------------------------------------------------------------
_TOKEN_SPLIT_RE = re.compile(r"[^a-z0-9а-яіїєґ/'.-]+")
_SUBTOKEN_SPLIT_RE = re.compile(r"[^a-z0-9а-яіїєґ]+")
_PURE_NUMBER_RE = re.compile(r"^\d+(?:[./]\d+)?$")

STOP_WORDS: frozenset[str] = frozenset(
    {
        "в",
        "у",
        "на",
        "з",
        "із",
        "зі",
        "та",
        "і",
        "й",
        "и",
        "а",
        "до",
        "від",
        "от",
        "для",
        "по",
        "під",
        "под",
        "при",
        "за",
        "або",
        "чи",
        "или",
        "без",
        "про",
        "the",
        "of",
        "for",
        "and",
        "or",
        "with",
        "in",
        "on",
        "to",
    }
)


_WORD_SLASH = re.compile(r"(?!(?<=л)/(?:год|ч)\b|(?<=l)/h\b|(?<=\d)/\d)/", re.I)
_GLUED_MEASURE = re.compile(r"(?<!\w)([a-zа-яіїєґ]{3,})(\d+(?:[.,]\d+)?)([a-zа-яіїєґ]+)\b", re.I)


def _separate_product_terms(text: str) -> str:
    """Keep fractional sizes, flow rates and SKU digits together."""
    if "/" in text:
        text = _WORD_SLASH.sub(" ", text)
    if _HAS_DIGIT_RE.search(text):
        text = _GLUED_MEASURE.sub(
            lambda m: f"{m[1]} {m[2]}{m[3]}" if m[3].lower() in _UNIT_NORM_MAP else m[0], text
        )
    return text


def _split_tokens(norm_text: str) -> list[str]:
    tokens: list[str] = []
    for raw in _TOKEN_SPLIT_RE.split(_separate_product_terms(norm_text)):
        cleaned = raw.strip("'.-/")
        if not cleaned:
            continue
        tokens.append(cleaned)
        # Also split hyphenated/slashed compounds (e.g. "pgv-100" -> "pgv", "100")
        if "-" in cleaned or "/" in cleaned or "." in cleaned:
            if not _PURE_NUMBER_RE.match(cleaned) and not _UNIT_TOKEN_RE.match(cleaned):
                for sub in _SUBTOKEN_SPLIT_RE.split(cleaned):
                    if sub and sub != cleaned:
                        tokens.append(sub)
    return tokens


_CHAR_BIT_MAP: dict[str, int] = {
    ch: 1 << idx
    for idx, ch in enumerate("abcdefghijklmnopqrstuvwxyz0123456789абвгдежзийклмнопрстуфхцчшщъыьэюяіїєґё")
}


@lru_cache(maxsize=32768)
def _char_mask(text: str) -> int:
    mask = 0
    get = _CHAR_BIT_MAP.get
    for ch in text:
        bit = get(ch)
        if bit:
            mask |= bit
    return mask


@dataclass(frozen=True, slots=True)
class QueryToken:
    raw: str
    norm: str
    folded: str
    stem: str
    folded_stem: str
    compact: str
    homoglyph: str
    phonetic: str
    lat_from_cyr: str
    cyr_from_lat: str
    layout_forms: tuple[str, ...]
    layout_folded: tuple[str, ...]
    layout_stems: tuple[str, ...]
    synonyms: frozenset[int]
    unit_equivs: frozenset[str]
    is_numeric: bool
    is_stop: bool
    subtokens: tuple["QueryToken", ...] = ()
    cyr_from_lat_folded: str = ""
    cyr_from_lat_stem: str = ""
    # Precomputed (cand, mult, budget, use_phonetic, char_mask) for Tier 10 fuzzy matching
    fuzzy_candidates: tuple[tuple[str, float, int, bool, int], ...] = ()


@dataclass(frozen=True, slots=True)
class PreparedQuery:
    raw: str
    norm: str
    compact: str
    homoglyph: str
    required: tuple[QueryToken, ...]
    optional: tuple[QueryToken, ...]
    _score_cache: dict[tuple[int, str, bool], float] = field(default_factory=dict, compare=False, hash=False, repr=False)


def _build_query_token(raw_chunk: str, norm: str, subtokens: tuple[QueryToken, ...] = ()) -> QueryToken:
    folded = fold_cyrillic(norm)
    stem = stem_token(norm)
    folded_stem = fold_cyrillic(stem)
    comp = compact_code(norm)
    homo = fold_homoglyphs(norm)
    # Phonetic normalization collapses repeated letters. Applying it to
    # codes would also collapse repeated digits (PV-105222 -> PV-1052).
    has_digits = bool(_HAS_DIGIT_RE.search(norm))
    phon = "" if has_digits else phonetic_key(norm)
    lat_c = cyr_to_lat(norm)
    cyr_l = lat_to_cyr(norm)

    layouts: list[str] = []
    for form in flip_layout_to_cyr(raw_chunk):
        if form and form != norm and form not in layouts:
            layouts.append(form)
    lat_flip = flip_layout_to_lat(raw_chunk)
    if lat_flip and lat_flip != norm and lat_flip not in layouts:
        layouts.append(lat_flip)

    layout_folded = tuple(dict.fromkeys(fold_cyrillic(f) for f in layouts if f))
    layout_stems = tuple(dict.fromkeys(fold_cyrillic(stem_token(f)) for f in layouts if f))

    syns = set(synonym_groups_for(norm))
    for lf in layouts:
        syns.update(synonym_groups_for(lf))
    if cyr_l and cyr_l != norm:
        syns.update(synonym_groups_for(cyr_l))

    unit_eq, _ = _unit_equivalents(norm)
    is_num = bool(_PURE_NUMBER_RE.match(norm))
    is_stop = norm in STOP_WORDS and not is_num

    cyr_l_folded = fold_cyrillic(cyr_l) if (not is_num and cyr_l and len(cyr_l) >= 3) else ""
    cyr_l_stem = fold_cyrillic(stem_token(cyr_l)) if cyr_l_folded else ""

    fuzzy_cands: list[tuple[str, float, int, bool, int]] = []
    if not has_digits:
        raw_cands: list[tuple[str, float, bool]] = [(folded, 1.0, False)]
        for lf in layout_folded:
            raw_cands.append((lf, 0.9, False))
        if phon and len(phon) >= 4:
            raw_cands.append((phon, 0.85, True))
        for cand, mult, use_phon in raw_cands:
            budget = _fuzzy_budget(len(cand))
            if use_phon:
                if len(cand) < 6:
                    continue
                budget = min(1, budget)
            if budget <= 0:
                continue
            fuzzy_cands.append((cand, mult, budget, use_phon, _char_mask(cand)))

    return QueryToken(
        raw=raw_chunk,
        norm=norm,
        folded=folded,
        stem=stem,
        folded_stem=folded_stem,
        compact=comp,
        homoglyph=homo,
        phonetic=phon,
        lat_from_cyr=lat_c,
        cyr_from_lat=cyr_l,
        layout_forms=tuple(layouts),
        layout_folded=layout_folded,
        layout_stems=layout_stems,
        synonyms=frozenset(syns),
        unit_equivs=frozenset(unit_eq),
        is_numeric=is_num,
        is_stop=is_stop,
        subtokens=subtokens,
        cyr_from_lat_folded=cyr_l_folded,
        cyr_from_lat_stem=cyr_l_stem,
        fuzzy_candidates=tuple(fuzzy_cands),
    )


def prepare_query(query: Any, *, max_len: int = 160) -> PreparedQuery | None:
    """Pre-parse a user search query once for fast multi-record scoring."""
    if query is None:
        return None
    raw_text = (query if isinstance(query, str) else str(query)).strip()
    if not raw_text:
        return None
    if max_len > 0 and len(raw_text) > max_len:
        raw_text = raw_text[:max_len].strip()
    norm_full = normalize_text(raw_text)
    if not norm_full:
        return None

    # First split raw text by whitespace so QWERTY->UK layout characters like
    # `,` (б), `.` (ю), `[` (х), `]` (ї), `;` (ж), `'` (є) stay attached inside the token!
    raw_chunks = _separate_product_terms(raw_text).split()
    # Apply unit gluing across adjacent whitespace tokens (e.g. "25 мм" -> "25mm", "0,5 л" -> "0.5l")
    merged_chunks: list[tuple[str, str]] = []
    idx = 0
    while idx < len(raw_chunks):
        cur = raw_chunks[idx]
        if idx + 1 < len(raw_chunks):
            nxt = raw_chunks[idx + 1]
            pair_norm = normalize_text(cur + " " + nxt)
            # Check glued unit ("25" + "мм" -> "25mm") or multi-word synonym ("rain" + "bird" -> "rainbird")
            if " " not in pair_norm:
                merged_chunks.append((cur + " " + nxt, pair_norm))
                idx += 2
                continue
            parts_pair = pair_norm.split()
            if len(parts_pair) == 2 and (parts_pair[0], parts_pair[1]) in _MULTIWORD_SYNONYMS:
                joined = _MULTIWORD_SYNONYMS[(parts_pair[0], parts_pair[1])]
                merged_chunks.append((cur + " " + nxt, joined))
                idx += 2
                continue
        cur_norm = normalize_text(cur)
        if cur_norm:
            merged_chunks.append((cur, cur_norm))
        idx += 1

    all_tokens: list[QueryToken] = []
    for raw_chunk, chunk_norm in merged_chunks:
        # Check if raw_chunk contains embedded QWERTY layout punctuation (e.g. "nhe,f" -> "труба")
        layout_candidates = flip_layout_to_cyr(raw_chunk)
        is_layout_word = any(cand.isalpha() and len(cand) >= 3 for cand in layout_candidates)
        if is_layout_word:
            # Build subtokens as fallback in case the user typed "hunter,gardena"
            subs = [
                _build_query_token(sub, sub)
                for sub in _SUBTOKEN_SPLIT_RE.split(chunk_norm)
                if sub and sub != chunk_norm
            ]
            cleaned = chunk_norm.strip("'.-/") or chunk_norm
            all_tokens.append(_build_query_token(raw_chunk, cleaned, tuple(subs)))
        else:
            # Handle normal punctuation-separated tokens (keep decimal/fraction/unit/code intact)
            pieces = [p.strip("'.-/") for p in _TOKEN_SPLIT_RE.split(chunk_norm) if p.strip("'.-/")]
            if not pieces:
                cleaned = chunk_norm.strip("'.-/")
                if cleaned:
                    all_tokens.append(_build_query_token(raw_chunk, cleaned))
            elif len(pieces) == 1:
                piece = pieces[0]
                subs = []
                if ("-" in piece or "/" in piece) and not _PURE_NUMBER_RE.match(piece) and not _UNIT_TOKEN_RE.match(piece):
                    subs = [_build_query_token(s, s) for s in _SUBTOKEN_SPLIT_RE.split(piece) if s]
                all_tokens.append(_build_query_token(raw_chunk, piece, tuple(subs)))
            else:
                for piece in pieces:
                    all_tokens.append(_build_query_token(piece, piece))

    if not all_tokens:
        return None

    non_stop = [t for t in all_tokens if not t.is_stop]
    if non_stop:
        required = tuple(non_stop)
        optional = tuple(t for t in all_tokens if t.is_stop)
    else:
        required = tuple(all_tokens)
        optional = ()

    return PreparedQuery(
        raw=raw_text,
        norm=norm_full,
        compact=compact_code(norm_full),
        homoglyph=fold_homoglyphs(norm_full),
        required=required,
        optional=optional,
    )


# ---------------------------------------------------------------------------
# Field Representation & Analytical Relevance Scoring
# ---------------------------------------------------------------------------
@dataclass(slots=True, frozen=True)
class _IndexedFieldCore:
    norm: str
    is_code: bool
    codes: frozenset[str]
    tokens: tuple[str, ...]
    token_set: frozenset[str]
    folded_set: frozenset[str]
    folded_list: tuple[str, ...]
    stem_set: frozenset[str]
    homoglyph_set: frozenset[str]
    phonetic_set: frozenset[str]
    synonym_ids: frozenset[int]
    unit_equiv_set: frozenset[str]
    bare_num_set: frozenset[str]
    folded_meta: tuple[tuple[str, int, int], ...]
    phonetic_meta: tuple[tuple[str, int, int], ...]


@dataclass(slots=True)
class _IndexedField:
    norm: str
    weight: float
    is_code: bool
    codes: frozenset[str]
    tokens: tuple[str, ...]
    token_set: frozenset[str]
    folded_set: frozenset[str]
    folded_list: tuple[str, ...]
    stem_set: frozenset[str]
    homoglyph_set: frozenset[str]
    phonetic_set: frozenset[str]
    synonym_ids: frozenset[int]
    unit_equiv_set: frozenset[str]
    bare_num_set: frozenset[str]


@lru_cache(maxsize=32768)
def _analyze_token(
    tok: str,
) -> tuple[str | None, str, str, str, str, frozenset[int], frozenset[str], str | None, tuple[str, int, int], tuple[str, int, int] | None]:
    no_apos = tok.replace("'", "") if "'" in tok else None
    ft = fold_cyrillic(tok)
    raw_stem = stem_token(tok)
    st = fold_cyrillic(raw_stem)
    homo = tok.translate(_HOMOGLYPH_TO_LAT)
    ph = _phonetic_key_norm(tok)
    syns: set[int] = set()
    no_dash = tok.replace("-", "") if "-" in tok else tok
    for variant in (tok, no_dash, ft, raw_stem, st):
        gids = _SYNONYM_INDEX.get(variant)
        if gids:
            syns.update(gids)
    if tok[0].isdigit():
        eqs, bare_num = _unit_equivalents(tok)
        eq_fs = frozenset(eqs)
    else:
        eq_fs = frozenset()
        bare_num = None
    ft_meta = (ft, len(ft), _char_mask(ft))
    ph_meta = (ph, len(ph), _char_mask(ph)) if ph else None
    return no_apos, ft, st, homo, ph, frozenset(syns), eq_fs, bare_num, ft_meta, ph_meta


def _compute_index_field_core(raw: str, is_code: bool) -> _IndexedFieldCore | None:
    norm = normalize_text(raw)
    if not norm:
        return None
    raw_tokens = _split_tokens(norm)
    token_set: set[str] = set()
    folded_set: set[str] = set()
    folded_meta_map: dict[str, tuple[str, int, int]] = {}
    stem_set: set[str] = set()
    homoglyph_set: set[str] = set()
    phonetic_set: set[str] = set()
    phonetic_meta_map: dict[str, tuple[str, int, int]] = {}
    synonym_ids: set[int] = set()
    unit_equiv_set: set[str] = set()
    bare_num_set: set[str] = set()

    for tok in raw_tokens:
        token_set.add(tok)
        no_apos, ft, st, homo, ph, syns, eqs, bare_num, ft_meta, ph_meta = _analyze_token(tok)
        if no_apos is not None:
            token_set.add(no_apos)
        folded_set.add(ft)
        folded_meta_map[ft] = ft_meta
        stem_set.add(st)
        homoglyph_set.add(homo)
        if ph:
            phonetic_set.add(ph)
            phonetic_meta_map[ph] = ph_meta  # type: ignore[assignment]
        if syns:
            synonym_ids.update(syns)
        if eqs:
            unit_equiv_set.update(eqs)
        if bare_num:
            bare_num_set.add(bare_num)

    # Adjacent bigrams for multi-word brands/terms (e.g., "Rain Bird" -> "rainbird")
    if " " in norm:
        word_list = norm.split()
        for a, b in zip(word_list, word_list[1:]):
            joined = a + b
            if (a, b) in _MULTIWORD_SYNONYMS or joined in _SYNONYM_INDEX:
                token_set.add(joined)
                fj = fold_cyrillic(joined)
                folded_set.add(fj)
                folded_meta_map[fj] = (fj, len(fj), _char_mask(fj))
                sj = stem_token(joined)
                for variant in (joined, joined.replace("-", ""), fj, sj, fold_cyrillic(sj)):
                    gids = _SYNONYM_INDEX.get(variant)
                    if gids:
                        synonym_ids.update(gids)
                ph = _phonetic_key_norm(joined)
                if ph:
                    phonetic_set.add(ph)
                    phonetic_meta_map[ph] = (ph, len(ph), _char_mask(ph))

    codes = _extract_code_variants_norm(norm)
    if is_code:
        for tok in raw_tokens:
            c = _compact_code_norm(tok)
            if c:
                codes.add(c)

    folded_list = tuple(folded_meta_map)
    folded_meta = tuple(folded_meta_map.values())
    phonetic_meta = tuple(phonetic_meta_map.values())

    return _IndexedFieldCore(
        norm=norm,
        is_code=is_code,
        codes=frozenset(codes),
        tokens=tuple(raw_tokens),
        token_set=frozenset(token_set),
        folded_set=frozenset(folded_set),
        folded_list=folded_list,
        stem_set=frozenset(stem_set),
        homoglyph_set=frozenset(homoglyph_set),
        phonetic_set=frozenset(phonetic_set),
        synonym_ids=frozenset(synonym_ids),
        unit_equiv_set=frozenset(unit_equiv_set),
        bare_num_set=frozenset(bare_num_set),
        folded_meta=folded_meta,
        phonetic_meta=phonetic_meta,
    )


@lru_cache(maxsize=65536)
def _index_field_core(raw: str, is_code: bool) -> _IndexedFieldCore | None:
    return _compute_index_field_core(raw, is_code)


def _index_field(text: Any, weight: float, is_code: bool = False) -> _IndexedField | None:
    if text is None:
        return None
    raw = text if isinstance(text, str) else str(text)
    if not raw or not raw.strip():
        return None
    core = (
        _compute_index_field_core(raw, bool(is_code))
        if len(raw) > _MAX_CACHE_TEXT_LEN
        else _index_field_core(raw, bool(is_code))
    )
    if core is None:
        return None
    return _IndexedField(
        norm=core.norm,
        weight=weight,
        is_code=core.is_code,
        codes=core.codes,
        tokens=core.tokens,
        token_set=core.token_set,
        folded_set=core.folded_set,
        folded_list=core.folded_list,
        stem_set=core.stem_set,
        homoglyph_set=core.homoglyph_set,
        phonetic_set=core.phonetic_set,
        synonym_ids=core.synonym_ids,
        unit_equiv_set=core.unit_equiv_set,
        bare_num_set=core.bare_num_set,
    )


def _score_token_in_field(qtok: QueryToken, field: _IndexedFieldCore | _IndexedField, min_score: float = 0.0) -> float:
    """Compute best match score of one query token against one indexed field."""
    # An explicit measurement is a constraint. Never match a different
    # dimension via a shared substring, phonetic alias or fuzzy spelling.
    if qtok.is_numeric and "/" in qtok.norm:
        return 600.0 if qtok.norm in field.token_set else 0.0
    if qtok.unit_equivs:
        if qtok.norm == field.norm:
            return 1000.0
        if qtok.norm in field.token_set:
            return 600.0
        return 0.0 if qtok.unit_equivs.isdisjoint(field.unit_equiv_set) else 580.0

    # Tier 1: Exact code / compact code match (e.g. PV-123 == pv123, SKU-1 == sku1)
    q_compact = qtok.compact
    if q_compact and q_compact in field.codes:
        if field.is_code or qtok.norm == field.norm:
            return 1000.0
        return 620.0

    # Tier 2: Exact full normalized field match
    if qtok.norm == field.norm:
        return 900.0

    # Tier 3: Code / field prefix match
    if field.is_code and q_compact and len(q_compact) >= 2:
        for c in field.codes:
            if c.startswith(q_compact):
                return 750.0

    # Tier 4: Exact token match (including apostrophe-stripped / folded Cyrillic / exact unit equivalent / bare number on unit field)
    q_norm = qtok.norm
    q_folded = qtok.folded
    if q_norm in field.token_set or q_folded in field.folded_set:
        return 600.0
    if qtok.is_numeric and q_norm in field.bare_num_set:
        return 560.0

    # Tier 5: Token prefix match
    if len(q_norm) >= 2:
        if qtok.is_numeric:
            # Strict numeric prefix boundary for non-code fields: "25" matches "25mm" (non-digit after 25),
            # NOT "250" unless in a code field!
            if field.is_code:
                for t in field.tokens:
                    if t.startswith(q_norm):
                        return 490.0
            q_len = len(q_norm)
            for t in field.tokens:
                if t.startswith(q_norm) and len(t) > q_len and not t[q_len].isdigit():
                    return 500.0
        else:
            for ft in field.folded_list:
                if ft.startswith(q_folded):
                    return 480.0

    # Tier 6: Stem match (e.g. "дощувачі" <-> "дощувач", "клапани" <-> "клапан")
    if not qtok.is_numeric and len(qtok.folded_stem) >= 3 and qtok.folded_stem in field.stem_set:
        return 420.0

    if min_score >= 380.0:
        return 0.0

    # Tier 7: Layout flip / Homoglyph / Phonetic transliteration match
    q_homo = qtok.homoglyph
    if q_homo and q_homo in field.homoglyph_set:
        return 380.0
    if not qtok.is_numeric and len(q_homo) >= 2:
        for h in field.homoglyph_set:
            if h.startswith(q_homo):
                return 360.0
    for lf in qtok.layout_folded:
        if lf in field.folded_set:
            return 370.0
        if len(lf) >= 3:
            for ft in field.folded_list:
                if ft.startswith(lf):
                    return 350.0
    for ls in qtok.layout_stems:
        if len(ls) >= 3 and ls in field.stem_set:
            return 345.0
    q_phon = qtok.phonetic
    if not qtok.is_numeric and q_phon and len(q_phon) >= 3:
        if q_phon in field.phonetic_set:
            return 360.0
        for ph in field.phonetic_set:
            if ph.startswith(q_phon):
                return 335.0
    if qtok.cyr_from_lat_folded:
        if qtok.cyr_from_lat_folded in field.folded_set or qtok.cyr_from_lat_stem in field.stem_set:
            return 355.0

    if min_score >= 300.0:
        return 0.0

    # Tier 8: Domain / brand synonym match
    if qtok.synonyms and not qtok.synonyms.isdisjoint(field.synonym_ids):
        return 300.0

    if min_score >= 260.0:
        return 0.0

    # Tier 9: Infix substring match (e.g., "100" inside "PGV-100", or "1234" inside phone/TTN)
    if len(q_compact) >= 2:
        for c in field.codes:
            if q_compact in c:
                if field.is_code:
                    return 260.0
                if not qtok.is_numeric or len(q_compact) >= 3:
                    return 220.0
                break
    if len(q_folded) >= 3 and not qtok.is_numeric:
        for ft in field.folded_list:
            if q_folded in ft:
                return 210.0

    if min_score >= 150.0:
        return 0.0

    # Tier 10: Bounded Damerau-Levenshtein for words only.
    fuzzy_cands = qtok.fuzzy_candidates
    if fuzzy_cands:
        best_fuzzy = 0.0
        folded_meta = field.folded_meta if isinstance(field, _IndexedFieldCore) else tuple(
            (ft, len(ft), _char_mask(ft)) for ft in field.folded_list
        )
        phonetic_meta = field.phonetic_meta if isinstance(field, _IndexedFieldCore) else tuple(
            (ph, len(ph), _char_mask(ph)) for ph in field.phonetic_set
        )
        for cand, mult, budget, use_phon, cmask in fuzzy_cands:
            clen = len(cand)
            target_pool = phonetic_meta if use_phon else folded_meta
            for ft, ft_len, fmask in target_pool:
                diff_len = ft_len - clen
                if -budget <= diff_len <= budget:
                    # Exact char-set lower bound: OSA distance >= max(|A\B|, |B\A|)
                    if (cmask & ~fmask).bit_count() > budget or (fmask & ~cmask).bit_count() > budget:
                        continue
                    dist = damerau_levenshtein_bounded(cand, ft, budget)
                    if dist is not None:
                        base = 150.0 if dist == 1 else 95.0
                        score = base * mult
                        if score > best_fuzzy:
                            best_fuzzy = score
                        if dist == 1 and mult == 1.0:
                            return best_fuzzy
                # Prefix fuzzy for longer target words (e.g. "дощувч" vs "дощувач")
                elif diff_len > budget and clen >= 5:
                    # Every char missing from ft is also missing from ft[:clen]
                    if (cmask & ~fmask).bit_count() > 1:
                        continue
                    dist = damerau_levenshtein_bounded(cand, ft[:clen], 1)
                    if dist is not None:
                        score = 110.0 * mult
                        if score > best_fuzzy:
                            best_fuzzy = score
        if best_fuzzy > 0.0:
            return best_fuzzy

    return 0.0


# A report may contain hundreds of thousands of distinct SKUs and names.
# Bound per-query retention while still reusing common categories and brands.
_MAX_QUERY_SCORES = 16384


def _score_query_unit(
    qtok: QueryToken,
    fields: list[tuple[_IndexedFieldCore, float]],
    score_cache: dict[tuple[int, str, bool], float],
) -> float:
    best = 0.0
    qid = id(qtok)
    cache_get = score_cache.get
    for core, weight in fields:
        if best >= 1000.0 * weight:
            continue
        ckey = (qid, core.norm, core.is_code)
        s = cache_get(ckey)
        if s is None:
            floor = best / weight if best > 0.0 else 0.0
            s = _score_token_in_field(qtok, core, floor)
            if len(score_cache) < _MAX_QUERY_SCORES and (floor == 0.0 or s > 0.0):
                score_cache[ckey] = s
        if s > 0.0:
            weighted = s * weight
            if weighted > best:
                best = weighted
    if best > 0.0:
        return best
    # Fallback: if the token had subtokens (e.g. "hunter,gardena" or "pgv-100"),
    # match if ALL subtokens match across the record's fields.
    if qtok.subtokens:
        sub_total = 0.0
        for sub in qtok.subtokens:
            sub_best = 0.0
            sid = id(sub)
            for core, weight in fields:
                if sub_best >= 1000.0 * weight:
                    continue
                ckey = (sid, core.norm, core.is_code)
                s = cache_get(ckey)
                if s is None:
                    floor = sub_best / weight if sub_best > 0.0 else 0.0
                    s = _score_token_in_field(sub, core, floor)
                    if len(score_cache) < _MAX_QUERY_SCORES and (floor == 0.0 or s > 0.0):
                        score_cache[ckey] = s
                if s > 0.0:
                    weighted = s * weight
                    if weighted > sub_best:
                        sub_best = weighted
            if sub_best <= 0.0:
                return 0.0
            sub_total += sub_best
        return sub_total / len(qtok.subtokens)
    return 0.0


def score_record(
    query: str | PreparedQuery | None,
    weighted_fields: Sequence[tuple[Any, float] | tuple[Any, float, bool]],
    *,
    max_len: int = 160,
) -> float:
    """Score a record against a search query across weighted fields.

    Each element of `weighted_fields` is either `(text, weight)` or `(text, weight, is_code)`.
    Returns 0.0 if any required query token fails to match, else a positive relevance score.
    """
    pq = query if isinstance(query, PreparedQuery) else prepare_query(query, max_len=max_len)
    if pq is None:
        return 1.0

    indexed: list[tuple[_IndexedFieldCore, float]] = []
    for entry in weighted_fields:
        if len(entry) == 3:
            text, weight, is_code = entry
        else:
            text, weight = entry
            is_code = False
        if text is None:
            continue
        raw = text if type(text) is str else str(text)
        if not raw or raw.isspace():
            continue
        core = _index_field_core(raw, bool(is_code))
        if core is not None:
            indexed.append((core, float(weight)))

    if not indexed:
        return 0.0

    # Whole-query exact code shortcut bonus
    whole_bonus = 0.0
    whole_code_match = False
    pq_compact = pq.compact
    pq_norm = pq.norm
    multi_req = len(pq.required) > 1
    for core, weight in indexed:
        if pq_compact and pq_compact in core.codes:
            whole_code_match = True
            b = (1200.0 if core.is_code else 600.0) * weight
            if b > whole_bonus:
                whole_bonus = b
        elif pq_norm == core.norm:
            b = 900.0 * weight
            if b > whole_bonus:
                whole_bonus = b
        elif multi_req and pq_norm in core.norm:
            b = 250.0 * weight
            if b > whole_bonus:
                whole_bonus = b

    score_cache = pq._score_cache
    total = 0.0
    for qtok in pq.required:
        token_score = _score_query_unit(qtok, indexed, score_cache)
        if token_score <= 0.0:
            # Allow whole-query exact compact code match (e.g. "PV 123" matching "PV-123")
            if whole_code_match and not qtok.unit_equivs and "/" not in qtok.norm:
                return whole_bonus
            return 0.0
        total += token_score

    for qtok in pq.optional:
        opt_score = _score_query_unit(qtok, indexed, score_cache)
        if opt_score > 0.0:
            total += opt_score * 0.1

    return total / len(pq.required) + whole_bonus


def filter_and_rank(
    records: Iterable[Any],
    query: str | None,
    fields_fn: Callable[[Any], Sequence[tuple[Any, float] | tuple[Any, float, bool]]],
    *,
    tie_key: Callable[[Any], Any] | None = None,
    max_len: int = 160,
    rank: bool = True,
) -> list[Any]:
    """Filter records matching `query` and optionally rank by descending relevance."""
    pq = prepare_query(query, max_len=max_len)
    if pq is None:
        return list(records)

    scored: list[tuple[float, int, Any]] = []
    for idx, record in enumerate(records):
        s = score_record(pq, fields_fn(record))
        if s > 0.0:
            scored.append((s, idx, record))

    if rank:
        if tie_key is not None:
            scored.sort(key=lambda item: (-item[0], tie_key(item[2]), item[1]))
        else:
            scored.sort(key=lambda item: (-item[0], item[1]))
    return [item[2] for item in scored]


# ---------------------------------------------------------------------------
# Recursive Category Hierarchy Utilities
# ---------------------------------------------------------------------------
def build_category_tree(
    categories: Mapping[str, str] | Iterable[Mapping[str, Any]],
    parents: Mapping[str, str | None] | None = None,
) -> tuple[dict[str, str], dict[str, set[str]], dict[str, str]]:
    """Build (names, descendants, full_paths) maps from category definitions.

    Accepts either:
    - `(names_dict, parents_dict)`, or
    - an iterable of dicts with `id`/`category`, `name`/`category_name`, `parent_id`/`category_parent_id`.
    """
    names: dict[str, str] = {}
    parent_of: dict[str, str | None] = {}

    if isinstance(categories, Mapping):
        for cid, cname in categories.items():
            if cid:
                names[str(cid)] = str(cname or cid)
        for cid, pid in (parents or {}).items():
            if cid:
                parent_of[str(cid)] = str(pid) if pid else None
    else:
        for row in categories:
            cid = row.get("id") or row.get("category")
            if not cid:
                continue
            cid_s = str(cid)
            cname = row.get("name") or row.get("category_name") or cid_s
            names.setdefault(cid_s, str(cname))
            pid = row.get("parent_id") if "parent_id" in row else row.get("category_parent_id")
            if cid_s not in parent_of or pid is not None:
                parent_of[cid_s] = str(pid) if pid else None

    children: dict[str, list[str]] = defaultdict(list)
    all_ids = set(names) | set(parent_of)
    for cid in all_ids:
        pid = parent_of.get(cid)
        if pid and pid != cid:
            children[pid].append(cid)

    # Cycle-safe and depth-bounded descendant computation (prevents O(C^2) explosion on pathological chains)
    descendants: dict[str, set[str]] = {}
    for cid in all_ids:
        visited: set[str] = set()
        stack: list[tuple[str, int]] = [(cid, 0)]
        while stack:
            curr, depth = stack.pop()
            if curr in visited:
                continue
            visited.add(curr)
            if len(visited) >= _MAX_CATEGORY_DESCENDANTS or depth >= _MAX_CATEGORY_DEPTH:
                continue
            for child in children.get(curr, ()):
                if child not in visited:
                    stack.append((child, depth + 1))
        descendants[cid] = visited

    # Cycle-safe and depth-bounded full path computation ("Root / Parent / Child")
    paths: dict[str, str] = {}
    for cid in all_ids:
        chain_names: list[str] = []
        seen: set[str] = set()
        curr: str | None = cid
        while curr and curr not in seen and len(chain_names) < _MAX_CATEGORY_DEPTH:
            seen.add(curr)
            chain_names.append(names.get(curr, curr))
            curr = parent_of.get(curr)
        chain_names.reverse()
        paths[cid] = " / ".join(chain_names)

    return names, descendants, paths


def expand_category_filter(
    filter_value: str | None,
    names: Mapping[str, str],
    descendants: Mapping[str, set[str]],
    paths: Mapping[str, str] | None = None,
) -> set[str] | None:
    """Resolve a category filter (ID or name, case-insensitive) to all matching category IDs + descendants."""
    if not filter_value or not str(filter_value).strip():
        return None
    target = str(filter_value).strip().casefold()
    matched_roots: set[str] = set()

    for cid in set(names) | set(descendants):
        if cid.casefold() == target:
            matched_roots.add(cid)
        elif str(names.get(cid, "")).strip().casefold() == target:
            matched_roots.add(cid)
        elif paths and str(paths.get(cid, "")).strip().casefold() == target:
            matched_roots.add(cid)

    if not matched_roots:
        # Unknown category filter -> match only the exact normalized value (yields 0 rows cleanly)
        return {target}

    expanded: set[str] = set()
    for root in matched_roots:
        for desc in descendants.get(root, {root}):
            expanded.add(desc.casefold())
    return expanded
