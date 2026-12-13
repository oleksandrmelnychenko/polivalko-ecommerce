export type TextRange = {
  start: number;
  end: number;
};

export type SearchField<T> = {
  name: string;
  weight?: number;
  isCode?: boolean;
  value: (item: T) => string | readonly (string | null | undefined)[] | null | undefined;
};

export type SearchOptions<T> = {
  fields: readonly SearchField<T>[];
  requireAllTokens?: boolean;
  allowPartialFallback?: boolean;
  tieBreaker?: (a: T, b: T) => number;
  limit?: number;
};

export type SearchMatch<T> = {
  item: T;
  score: number;
  matchedFields: string[];
  exact: boolean;
  approximate: boolean;
};

export type CategoryTreeNodeLike = {
  id: string;
  parentId?: string | null;
  name: string;
  slug?: string | null;
  code?: string | null;
  description?: string | null;
  seoTitle?: string | null;
  seoDescription?: string | null;
  extra?: readonly (string | null | undefined)[] | null;
};

export type CategoryTreeMatch<T extends CategoryTreeNodeLike> = {
  item: T;
  score: number;
  breadcrumb: string;
  ancestorNames: string[];
  ancestorIds: string[];
  depth: number;
};

export type CategoryTreeSearchResult<T extends CategoryTreeNodeLike> = {
  matches: CategoryTreeMatch<T>[];
  directMatchIds: Set<string>;
  visibleIds: Set<string>;
  breadcrumbById: Map<string, string>;
};

export const ukCollator = new Intl.Collator("uk", {
  numeric: true,
  sensitivity: "base",
});

export function ukCompare(a: string | null | undefined, b: string | null | undefined): number {
  const sa = (a ?? "").trim();
  const sb = (b ?? "").trim();
  if (!sa && !sb) return 0;
  if (!sa) return 1;
  if (!sb) return -1;
  return ukCollator.compare(sa, sb);
}

export function compareSortableValues(
  a: unknown,
  b: unknown,
): number {
  const aEmpty = a === null || a === undefined || a === "" || (typeof a === "number" && Number.isNaN(a));
  const bEmpty = b === null || b === undefined || b === "" || (typeof b === "number" && Number.isNaN(b));
  if (aEmpty && bEmpty) return 0;
  if (aEmpty) return 1;
  if (bEmpty) return -1;

  if (typeof a === "number" && typeof b === "number") {
    return a - b;
  }
  if (typeof a === "boolean" && typeof b === "boolean") {
    return Number(a) - Number(b);
  }
  if (a instanceof Date && b instanceof Date) {
    return a.getTime() - b.getTime();
  }
  return ukCollator.compare(String(a), String(b));
}

const CYRILLIC_FOLD: Record<string, string> = {
  "є": "е",
  "ё": "е",
  "э": "е",
  "і": "и",
  "ї": "и",
  "ы": "и",
  "ґ": "г",
  "ў": "у",
  "ъ": "",
};

const LATIN_EXTRA_FOLD: Record<string, string> = {
  "ß": "ss",
  "ł": "l",
  "ø": "o",
  "æ": "ae",
  "œ": "oe",
  "đ": "d",
};

const HOMOGLYPH_TO_LATIN: Record<string, string> = {
  "а": "a",
  "в": "b",
  "с": "c",
  "е": "e",
  "є": "e",
  "ё": "e",
  "э": "e",
  "н": "h",
  "і": "i",
  "ї": "i",
  "к": "k",
  "м": "m",
  "о": "o",
  "р": "p",
  "т": "t",
  "х": "x",
  "у": "y",
};

const QWERTY_TO_UK: Record<string, string> = {
  q: "й", w: "ц", e: "у", r: "к", t: "е", y: "н", u: "г", i: "ш", o: "щ", p: "з",
  "[": "х", "]": "ї", a: "ф", s: "і", d: "в", f: "а", g: "п", h: "р", j: "о", k: "л",
  l: "д", ";": "ж", "'": "є", z: "я", x: "ч", c: "с", v: "м", b: "и", n: "т", m: "ь",
  ",": "б", ".": "ю", "`": "'",
};

const QWERTY_TO_RU: Record<string, string> = {
  ...QWERTY_TO_UK,
  s: "ы",
  "]": "ъ",
  "'": "э",
  "`": "ё",
};

const CYR_TO_QWERTY: Record<string, string> = {};
for (const [k, v] of Object.entries(QWERTY_TO_UK)) {
  CYR_TO_QWERTY[v] = k;
}
CYR_TO_QWERTY["ы"] = "s";
CYR_TO_QWERTY["ъ"] = "]";
CYR_TO_QWERTY["э"] = "'";
CYR_TO_QWERTY["ё"] = "`";
CYR_TO_QWERTY["ґ"] = "u";

const CYR_TO_LAT_PRIMARY: Record<string, string> = {
  "а": "a", "б": "b", "в": "v", "г": "g", "ґ": "g", "д": "d", "е": "e", "є": "ye", "ё": "e",
  "ж": "zh", "з": "z", "и": "i", "і": "i", "ї": "yi", "й": "y", "к": "k", "л": "l", "м": "m",
  "н": "n", "о": "o", "п": "p", "р": "r", "с": "s", "т": "t", "у": "u", "ф": "f", "х": "h",
  "ц": "ts", "ч": "ch", "ш": "sh", "щ": "shch", "ь": "", "ъ": "", "ю": "yu", "я": "ya",
  "ы": "y", "э": "e",
};

const CYR_TO_LAT_ALT: Record<string, string> = {
  ...CYR_TO_LAT_PRIMARY,
  "г": "h",
  "и": "y",
  "х": "kh",
  "ц": "c",
  "к": "c",
  "в": "w",
  "є": "e",
  "ї": "i",
};

const LAT_TO_CYR_DIGRAPHS: readonly [string, string][] = [
  ["shch", "щ"],
  ["sch", "щ"],
  ["zh", "ж"],
  ["kh", "х"],
  ["ts", "ц"],
  ["tz", "ц"],
  ["ch", "ч"],
  ["sh", "ш"],
  ["yu", "ю"],
  ["iu", "ю"],
  ["ya", "я"],
  ["ia", "я"],
  ["ye", "е"],
  ["ie", "е"],
  ["yi", "и"],
  ["ph", "ф"],
  ["ck", "к"],
  ["qu", "кв"],
  ["oo", "у"],
  ["ee", "и"],
  ["th", "т"],
];

const LAT_TO_CYR_SINGLE: Record<string, string> = {
  a: "а", b: "б", c: "к", d: "д", e: "е", f: "ф", g: "г", h: "г", i: "и", j: "дж",
  k: "к", l: "л", m: "м", n: "н", o: "о", p: "п", q: "к", r: "р", s: "с", t: "т",
  u: "у", v: "в", w: "в", x: "кс", y: "и", z: "з",
};

const LAT_TO_CYR_ALT: Record<string, string> = {
  ...LAT_TO_CYR_SINGLE,
  c: "с",
  h: "х",
  j: "й",
  y: "й",
};

const UNIT_CANONICAL: Record<string, string> = {
  "мм": "mm",
  "mm": "mm",
  "см": "cm",
  "cm": "cm",
  "м": "m",
  "m": "m",
  "кг": "kg",
  "kg": "kg",
  "г": "g",
  "гр": "g",
  "g": "g",
  "л": "l",
  "l": "l",
  "л/год": "l/h",
  "л/ч": "l/h",
  "l/h": "l/h",
  "мл": "ml",
  "ml": "ml",
  "шт": "pcs",
  "pcs": "pcs",
  "бар": "bar",
  "bar": "bar",
  "атм": "bar",
  "вт": "w",
  "w": "w",
  "квт": "kw",
  "kw": "kw",
  "в": "v",
  "v": "v",
};

const PHONETIC_BRAND_ALIASES: Record<string, readonly string[]> = {
  "гардена": ["gardena"],
  "гарден": ["gardena"],
  "хантер": ["hunter"],
  "гантер": ["hunter"],
  "реинберд": ["rainbird", "rain"],
  "реин": ["rain"],
  "фискарс": ["fiskars"],
  "целфаст": ["cellfast"],
  "целлфаст": ["cellfast"],
  "селфаст": ["cellfast"],
  "клабер": ["claber"],
  "клебер": ["claber"],
  "керхер": ["karcher"],
  "кархер": ["karcher"],
  "грюнтек": ["gruntek"],
  "грунтек": ["gruntek"],
  "брадас": ["bradas"],
  "штил": ["stihl"],
  "хускварна": ["husqvarna"],
  "педроло": ["pedrollo"],
  "педролло": ["pedrollo"],
  "спрут": ["sprut"],
  "акватика": ["aquatica"],
  "иритек": ["irritec"],
  "ирритек": ["irritec"],
  "униделта": ["unidelta"],
  "престо": ["presto"],
  "бош": ["bosch"],
  "макита": ["makita"],
  "девалт": ["dewalt"],
  "осмокот": ["osmocote"],
  "плантафол": ["plantafol"],
  "мастер": ["master"],
  "яра": ["yara"],
  "баиер": ["bayer"],
  "сингента": ["syngenta"],
  "удобрение": ["добрив"],
  "удобрения": ["добрив"],
  "семена": ["насин"],
  "опрыскивател": ["обприскувач"],
  "оприскивател": ["обприскувач"],
  "капелн": ["крапелн"],
  "дождевател": ["дощувач"],
  "газон": ["газон", "hazon"],
  "фитинг": ["фитинг", "fiting"],
};

const FRACTION_MAP: Record<string, string> = {
  "½": "1/2",
  "¼": "1/4",
  "¾": "3/4",
  "⅓": "1/3",
  "⅔": "2/3",
  "⅛": "1/8",
  "⅜": "3/8",
  "⅝": "5/8",
  "⅞": "7/8",
};

const CYRILLIC_RE = /[\u0400-\u04ff]/;
const LATIN_RE = /[a-z]/;

function foldChar(ch: string): string {
  if (ch in CYRILLIC_FOLD) return CYRILLIC_FOLD[ch];
  if (ch in LATIN_EXTRA_FOLD) return LATIN_EXTRA_FOLD[ch];
  if (ch in FRACTION_MAP) return FRACTION_MAP[ch];
  if (!CYRILLIC_RE.test(ch)) {
    const stripped = ch.normalize("NFD").replace(/[\u0300-\u036f]/g, "");
    if (stripped) return stripped;
  }
  return ch;
}

export function normalizeSearchText(input: string | null | undefined): string {
  if (!input) return "";
  // Separate numero/hash signs before NFKC (since NFKC turns "№" into "No")
  let s = input
    .replace(/№\s*/g, " № ")
    .replace(/#\s*(\d)/g, " # $1")
    .normalize("NFKC")
    .toLocaleLowerCase("uk");

  // Remove intra-word apostrophes so м'яч == мяч, кам'янець == камянець
  s = s.replace(/([a-z\u0400-\u04ff])['’`ʼʹˈ]([a-z\u0400-\u04ff])/gi, "$1$2");

  // Standardize quotes, dashes, fraction slashes, dimensions, decimals
  s = s
    .replace(/[″“”„«»]/g, '"')
    .replace(/[–—−]/g, "-")
    .replace(/[\u2044\u2215]/g, "/")
    .replace(/(\d),(\d)/g, "$1.$2")
    .replace(/(\d)\s*[×*хx]\s*(\d)/gi, "$1x$2")
    .replace(/[ø⌀]\s*(\d)/gi, "$1");

  let out = "";
  for (let i = 0; i < s.length; i++) {
    out += foldChar(s[i]);
  }
  return out.replace(/\s+/g, " ").trim();
}

export function foldHomoglyphs(input: string): string {
  let out = "";
  const lower = input.toLowerCase();
  for (let i = 0; i < lower.length; i++) {
    const ch = lower[i];
    out += HOMOGLYPH_TO_LATIN[ch] ?? ch;
  }
  return out;
}

const UNIT_EXTRACT_RE = /(\d+(?:\.\d+)?)\s*(л\/год|л\/ч|l\/h|мм|mm|см|cm|кг|kg|мл|ml|гр|шт|pcs|бар|bar|атм|квт|kw|вт|м|m|г|g|л|l|в|v|w)(?![a-z\u0400-\u04ff])/gi;
const FRAC_EXTRACT_RE = /(\d+\/\d+)"?/g;
const TOKEN_MATCH_RE = /[a-z0-9\u0400-\u04ff]+(?:[./][a-z0-9\u0400-\u04ff]+)*"?/gi;
const TRIM_QUOTES_RE = /^"+|"+$/g;
const FRAC_INCH_RE = /^\d+\/\d+"$/;
const GLUED_UNIT_RE = /^(\d+(?:\.\d+)?)([a-z\u0400-\u04ff]+)$/i;
const DIM_RE = /^\d+x\d+$/i;
const NON_CODE_CHARS_RE = /[^a-z0-9\u0400-\u04ff]/g;

export function compactCode(input: string | null | undefined): string {
  if (!input) return "";
  const norm = normalizeSearchText(input);
  return foldHomoglyphs(norm).replace(NON_CODE_CHARS_RE, "");
}

export function normalizeUnits(normalizedText: string): string[] {
  const extras: string[] = [];
  UNIT_EXTRACT_RE.lastIndex = 0;
  let match: RegExpExecArray | null;
  while ((match = UNIT_EXTRACT_RE.exec(normalizedText)) !== null) {
    const num = match[1];
    const unitKey = match[2].toLowerCase();
    const canon = UNIT_CANONICAL[unitKey];
    if (canon) {
      extras.push(`${num}${canon}`);
      // Cross-unit equivalence: 500ml <-> 0.5l, 1000g <-> 1kg
      const val = Number(num);
      if (Number.isFinite(val) && val > 0) {
        if (canon === "mm") extras.push(`${val / 10}cm`);
        else if (canon === "cm") {
          extras.push(`${Number((val * 10).toFixed(6))}mm`, `${val / 100}m`);
        } else if (canon === "m") extras.push(`${Number((val * 100).toFixed(6))}cm`);
        else if (canon === "ml" && val >= 100) extras.push(`${Number((val / 1000).toFixed(3))}l`);
        else if (canon === "l" && val < 10) extras.push(`${Math.round(val * 1000)}ml`);
        else if (canon === "g" && val >= 100) extras.push(`${Number((val / 1000).toFixed(3))}kg`);
        else if (canon === "kg" && val < 10) extras.push(`${Math.round(val * 1000)}g`);
      }
    }
  }
  // Fractions with optional inches: 1/2" <-> 1/2
  FRAC_EXTRACT_RE.lastIndex = 0;
  while ((match = FRAC_EXTRACT_RE.exec(normalizedText)) !== null) {
    extras.push(match[1]);
    extras.push(`${match[1]}"`);
  }
  return extras;
}

// Split word separators without breaking 1/2, 4л/год or PV-105221.
function separateProductTerms(text: string): string {
  if (text.includes("/")) {
    text = text.replace(/(?!(?<=л)\/(?:год|ч)(?![а-яіїєґ])|(?<=l)\/h\b|(?<=\d)\/\d)\//gi, " ");
  }
  if (/\d/.test(text)) {
    text = text.replace(/(^|[\s,;])([a-zа-яіїєґ]{3,})(\d+(?:[.,]\d+)?)([a-zа-яіїєґ]+)(?=$|[\s,;])/gi,
      (whole, sep, word, number, unit) => Object.hasOwn(UNIT_CANONICAL, unit.toLowerCase())
        ? sep + word + " " + number + unit
        : whole);
  }
  return text;
}

export function tokenizeSearch(normalizedText: string): string[] {
  if (!normalizedText) return [];
  const raw = separateProductTerms(normalizedText).match(TOKEN_MATCH_RE) ?? [];
  const seen = new Set<string>();
  const tokens: string[] = [];

  const push = (t: string) => {
    if (t && !seen.has(t)) {
      seen.add(t);
      tokens.push(t);
    }
  };

  for (const tok of raw) {
    const clean = tok.replace(TRIM_QUOTES_RE, "");
    if (tok.endsWith('"') && FRAC_INCH_RE.test(tok)) {
      push(tok);
      push(clean);
    } else {
      push(clean);
    }
    // Split glued number+unit like "25мм" -> "25", "мм", "25mm"
    const glued = clean.match(GLUED_UNIT_RE);
    if (glued) {
      const unitKey = glued[2].toLowerCase();
      const canon = UNIT_CANONICAL[unitKey];
      if (canon) {
        push(`${glued[1]}${canon}`);
        push(glued[1]);
        push(canon);
      }
    }
    // Split dimension like "20x25" -> "20", "25"
    if (DIM_RE.test(clean)) {
      const parts = clean.toLowerCase().split("x");
      for (const p of parts) push(p);
    }
  }

  for (const unitTok of normalizeUnits(normalizedText)) {
    push(unitTok);
  }
  return tokens;
}

export function cyrillicToLatin(text: string): string[] {
  const norm = text.toLocaleLowerCase("uk");
  if (!CYRILLIC_RE.test(norm)) return [];
  let p = "";
  let a = "";
  for (let i = 0; i < norm.length; i++) {
    const ch = norm[i];
    p += CYR_TO_LAT_PRIMARY[ch] ?? ch;
    a += CYR_TO_LAT_ALT[ch] ?? ch;
  }
  return p === a ? [p] : [p, a];
}

export function latinToCyrillic(text: string): string[] {
  const norm = text.toLowerCase();
  if (!LATIN_RE.test(norm)) return [];

  const convert = (singleMap: Record<string, string>) => {
    let out = "";
    let i = 0;
    while (i < norm.length) {
      let matched = false;
      for (const [lat, cyr] of LAT_TO_CYR_DIGRAPHS) {
        if (norm.startsWith(lat, i)) {
          out += cyr;
          i += lat.length;
          matched = true;
          break;
        }
      }
      if (!matched) {
        const ch = norm[i];
        out += singleMap[ch] ?? ch;
        i++;
      }
    }
    return normalizeSearchText(out);
  };

  const primary = convert(LAT_TO_CYR_SINGLE);
  const alt = convert(LAT_TO_CYR_ALT);
  return primary === alt ? [primary] : [primary, alt];
}

export function flipKeyboardLayout(text: string): string[] {
  if (!text) return [];
  const lower = text.toLocaleLowerCase("uk");
  const results = new Set<string>();

  if (LATIN_RE.test(lower) || /[\[\];',.`]/.test(lower)) {
    let uk = "";
    let ru = "";
    for (let i = 0; i < lower.length; i++) {
      const ch = lower[i];
      uk += QWERTY_TO_UK[ch] ?? ch;
      ru += QWERTY_TO_RU[ch] ?? ch;
    }
    const normUk = normalizeSearchText(uk);
    const normRu = normalizeSearchText(ru);
    if (normUk && normUk !== normalizeSearchText(lower)) results.add(normUk);
    if (normRu && normRu !== normalizeSearchText(lower)) results.add(normRu);
  }

  if (CYRILLIC_RE.test(lower)) {
    let lat = "";
    for (let i = 0; i < lower.length; i++) {
      const ch = lower[i];
      lat += CYR_TO_QWERTY[ch] ?? ch;
    }
    const normLat = normalizeSearchText(lat);
    if (normLat && normLat !== normalizeSearchText(lower)) results.add(normLat);
  }

  return Array.from(results);
}

let dlBufA = new Int32Array(64);
let dlBufB = new Int32Array(64);
let dlBufC = new Int32Array(64);

function ensureDlBuffers(minSize: number) {
  if (dlBufA.length >= minSize) return;
  let size = dlBufA.length;
  while (size < minSize) size *= 2;
  dlBufA = new Int32Array(size);
  dlBufB = new Int32Array(size);
  dlBufC = new Int32Array(size);
}

export function damerauLevenshtein(a: string, b: string, maxDistance: number): number {
  const lenA = a.length;
  const lenB = b.length;
  if (Math.abs(lenA - lenB) > maxDistance) return maxDistance + 1;
  if (a === b) return 0;
  if (lenA === 0) return lenB;
  if (lenB === 0) return lenA;

  ensureDlBuffers(lenB + 1);
  let prevPrev = dlBufA;
  let prev = dlBufB;
  let curr = dlBufC;

  for (let j = 0; j <= lenB; j++) prev[j] = j;

  for (let i = 1; i <= lenA; i++) {
    curr[0] = i;
    let rowMin = i;
    const chA = a.charCodeAt(i - 1);

    for (let j = 1; j <= lenB; j++) {
      const chB = b.charCodeAt(j - 1);
      const cost = chA === chB ? 0 : 1;
      let val = prev[j] + 1; // deletion
      const ins = curr[j - 1] + 1; // insertion
      const sub = prev[j - 1] + cost; // substitution
      if (ins < val) val = ins;
      if (sub < val) val = sub;

      if (
        i > 1 &&
        j > 1 &&
        chA === b.charCodeAt(j - 2) &&
        a.charCodeAt(i - 2) === chB
      ) {
        const trans = prevPrev[j - 2] + 1;
        if (trans < val) val = trans;
      }

      curr[j] = val;
      if (val < rowMin) rowMin = val;
    }

    if (rowMin > maxDistance) return maxDistance + 1;

    const tmp = prevPrev;
    prevPrev = prev;
    prev = curr;
    curr = tmp;
  }

  return prev[lenB];
}

function maxFuzzyEdits(len: number): number {
  if (len <= 3) return 0;
  if (len <= 6) return 1;
  return 2;
}

type PreparedQueryToken = {
  raw: string;
  norm: string;
  compact: string;
  variants: string[];
  layoutVariants: string[];
  aliasVariants: string[];
  isNumeric: boolean;
  measurement: boolean;
  fuzzy: { text: string; edits: number }[];
  sharedScores: Map<PreparedFieldValue, TokenMatchScore | null>;
};

type PreparedQuery = {
  raw: string;
  norm: string;
  compact: string;
  tokens: PreparedQueryToken[];
  fullLayoutVariants: string[];
};

function prepareQuery(rawQuery: string): PreparedQuery {
  const trimmed = rawQuery.trim();
  const norm = normalizeSearchText(trimmed);
  const compact = compactCode(trimmed);
  const fullLayoutVariants = flipKeyboardLayout(trimmed);

  // Preserve original raw whitespace chunks so layout flip sees punctuation like ',' and '.' in "uhf,ks"
  const rawChunks = separateProductTerms(trimmed).split(/\s+/).filter(Boolean);
  const tokenMap = new Map<string, PreparedQueryToken>();

  const registerToken = (rawChunk: string, normTok: string) => {
    if (!normTok || tokenMap.has(normTok)) return;
    const variants = new Set<string>();
    const layoutVariants = new Set<string>();
    const aliasVariants = new Set<string>();

    // Codes, dimensions and quantities must not be spell-corrected.
    if (/\d/.test(normTok)) {
      const units = normalizeUnits(normTok);
      tokenMap.set(normTok, {
        raw: rawChunk, norm: normTok, compact: compactCode(rawChunk),
        measurement: units.length > 0,
        variants: units.filter(v => v !== normTok),
        layoutVariants: [], aliasVariants: [], isNumeric: true,
        fuzzy: [], sharedScores: new Map(),
      });
      return;
    }

    // Transliteration in both directions
    for (const v of cyrillicToLatin(normTok)) {
      if (v && v !== normTok) variants.add(v);
    }
    for (const v of latinToCyrillic(normTok)) {
      if (v && v !== normTok) variants.add(v);
    }
    const homo = foldHomoglyphs(normTok);
    if (homo && homo !== normTok) variants.add(homo);

    // Keyboard layout flips from rawChunk (preserving , . [ ] ; ')
    for (const flipped of flipKeyboardLayout(rawChunk)) {
      for (const ft of tokenizeSearch(flipped)) {
        if (ft && ft !== normTok) {
          layoutVariants.add(ft);
          for (const tv of cyrillicToLatin(ft)) if (tv) layoutVariants.add(tv);
          for (const tv of latinToCyrillic(ft)) if (tv) layoutVariants.add(tv);
        }
      }
    }

    // Phonetic / RU-UK domain aliases
    const aliasHit = PHONETIC_BRAND_ALIASES[normTok];
    if (aliasHit) {
      for (const al of aliasHit) aliasVariants.add(al);
    } else if (normTok.length >= 4) {
      for (const [key, vals] of Object.entries(PHONETIC_BRAND_ALIASES)) {
        if (key.startsWith(normTok) || normTok.startsWith(key)) {
          for (const al of vals) aliasVariants.add(al);
        }
      }
    }

    tokenMap.set(normTok, {
      raw: rawChunk,
      norm: normTok,
      compact: compactCode(rawChunk),
      variants: Array.from(variants),
      layoutVariants: Array.from(layoutVariants),
      aliasVariants: Array.from(aliasVariants),
      isNumeric: false, measurement: false,
      fuzzy: [],
      sharedScores: new Map(),
    });
  };

  for (let i = 0; i < rawChunks.length; i++) {
    const chunk = rawChunks[i];
    const normalized = normalizeSearchText(chunk);
    const next = rawChunks[i + 1]?.toLowerCase();
    if (/^\d+(?:\.\d+)?$/.test(normalized) && Object.hasOwn(UNIT_CANONICAL, next)) {
      registerToken(chunk + rawChunks[++i], normalized + UNIT_CANONICAL[next]);
      continue;
    }
    // A hyphenated SKU is one code. Do not search for just its first letters.
    if (/\d/.test(normalized) && /^[a-z0-9\u0400-\u04ff]+(?:[-_][a-z0-9\u0400-\u04ff]+)+$/i.test(normalized)) {
      registerToken(chunk, compactCode(chunk));
      continue;
    }
    // Split words before adding derived forms. Fractions and decimals stay together.
    const parts = normalized.replace(/(?<=[a-z\u0400-\u04ff])\.|\.(?=[a-z\u0400-\u04ff])/gi, " ")
      .match(TOKEN_MATCH_RE) ?? [];
    if (parts.length === 0) {
      for (const f of flipKeyboardLayout(chunk)) {
        for (const ft of tokenizeSearch(f)) registerToken(chunk, ft);
      }
      continue;
    }
    for (const part of parts) {
      registerToken(parts.length === 1 ? chunk : part, part);
      // On a Ukrainian keyboard a comma can be a letter (uhf,ks -> граблі).
      if (parts.length > 1 && /^[a-z,.;']+$/i.test(chunk)) {
        const entry = tokenMap.get(part)!;
        for (const flip of flipKeyboardLayout(chunk)) {
          if (/^[а-яіїєґ]+$/i.test(flip)) entry.layoutVariants.push(flip);
        }
      }
    }
  }

  const tokens = Array.from(tokenMap.values());
  for (const t of tokens) {
    if (t.isNumeric) continue;
    for (const text of new Set([t.norm, ...t.variants, ...t.layoutVariants])) {
      const edits = maxFuzzyEdits(text.length);
      if (edits) t.fuzzy.push({ text, edits });
    }
  }

  return {
    raw: trimmed,
    norm,
    compact,
    tokens,
    fullLayoutVariants,
  };
}

type PreparedFieldValue = {
  fieldName: string;
  weight: number;
  isCode: boolean;
  norm: string;
  compact: string;
  tokens: string[];
  latinTokens: string[] | null;
  shared: boolean;
};

function getLatinTokens(field: PreparedFieldValue): string[] {
  if (field.latinTokens !== null) return field.latinTokens;
  const latinSet = new Set<string>();
  for (const t of field.tokens) {
    for (const lv of cyrillicToLatin(t)) {
      if (lv) latinSet.add(lv);
    }
  }
  field.latinTokens = Array.from(latinSet);
  return field.latinTokens;
}

type TokenMatchScore = {
  multiplier: number;
  exact: boolean;
  approximate: boolean;
};

function scoreTokenAgainstField(
  qTok: PreparedQueryToken,
  field: PreparedFieldValue,
): TokenMatchScore | null {
  if (!field.norm) return null;

  // Measurements match whole equivalent tokens only (25mm must not match 125mm).
  if (qTok.measurement) {
    if (field.tokens.includes(qTok.norm)) return { multiplier: 1, exact: true, approximate: false };
    if (qTok.variants.some(v => field.tokens.includes(v))) return { multiplier: 0.88, exact: false, approximate: false };
    return null;
  }

  // 1. Exact code match (SKU, barcode, external code, warehouse number)
  if (field.isCode && qTok.compact.length >= 2) {
    if (field.compact === qTok.compact) {
      return { multiplier: 1.35, exact: true, approximate: false };
    }
    if (field.compact.startsWith(qTok.compact)) {
      return { multiplier: 1.15, exact: false, approximate: false };
    }
    if (qTok.compact.length >= 3 && field.compact.includes(qTok.compact)) {
      return { multiplier: 0.9, exact: false, approximate: false };
    }
  }

  // 2. Direct token checks (exact > prefix > substring)
  for (const ft of field.tokens) {
    if (ft === qTok.norm) {
      return { multiplier: 1.0, exact: true, approximate: false };
    }
  }
  for (const ft of field.tokens) {
    if (ft.startsWith(qTok.norm)) {
      // Exact numeric token "5" shouldn't get high prefix score on "50" compared to exact "5"
      const mult = qTok.isNumeric ? 0.65 : 0.9;
      return { multiplier: mult, exact: false, approximate: false };
    }
  }
  if (qTok.norm.length >= 2 && field.norm.includes(qTok.norm)) {
    const mult = qTok.isNumeric ? 0.45 : 0.72;
    return { multiplier: mult, exact: false, approximate: false };
  }

  // 3. Transliteration, homoglyphs, canonical units, aliases
  if (qTok.variants.length > 0) {
    const latinTokens = getLatinTokens(field);
    for (const v of qTok.variants) {
      for (const ft of field.tokens) {
        if (ft === v) return { multiplier: 0.88, exact: false, approximate: false };
        if (ft.startsWith(v)) return { multiplier: 0.8, exact: false, approximate: false };
      }
      for (const lt of latinTokens) {
        if (lt === v) return { multiplier: 0.85, exact: false, approximate: false };
        if (lt.startsWith(v)) return { multiplier: 0.78, exact: false, approximate: false };
      }
      if (v.length >= 3 && field.norm.includes(v)) {
        return { multiplier: 0.68, exact: false, approximate: false };
      }
    }
  }

  for (const al of qTok.aliasVariants) {
    for (const ft of field.tokens) {
      if (ft === al || ft.startsWith(al)) {
        return { multiplier: 0.82, exact: false, approximate: false };
      }
    }
    if (al.length >= 3 && field.norm.includes(al)) {
      return { multiplier: 0.7, exact: false, approximate: false };
    }
  }

  // 4. Keyboard layout flip variants (qwerty <-> йцукен)
  for (const lv of qTok.layoutVariants) {
    for (const ft of field.tokens) {
      if (ft === lv) return { multiplier: 0.86, exact: false, approximate: true };
      if (ft.startsWith(lv)) return { multiplier: 0.78, exact: false, approximate: true };
    }
    if (lv.length >= 3 && field.norm.includes(lv)) {
      return { multiplier: 0.65, exact: false, approximate: true };
    }
  }

  // 5. Compact code match on non-code fields (e.g. "MP-100" inside product title matching "мр100")
  if (qTok.compact.length >= 3 && field.compact.includes(qTok.compact)) {
    return { multiplier: 0.76, exact: false, approximate: false };
  }

  // 6. Bounded Damerau-Levenshtein fuzzy (including first-letter typos & prefix fuzzy)
  if (qTok.fuzzy.length === 0 || field.isCode) return null;
  let bestFuzzy = 0;

  for (const { text: cand, edits: maxEdits } of qTok.fuzzy) {

    for (const ft of field.tokens) {
      if (ft.length < Math.max(3, cand.length - maxEdits) || /\d/.test(ft)) continue;
      // At least one of the first edits+1 characters survives, even after a swap.
      if (ft.slice(0, 2 * maxEdits + 1).indexOf(cand[0]) < 0 &&
          ft.slice(0, 2 * maxEdits + 1).indexOf(cand[1]) < 0 &&
          (maxEdits === 1 || ft.slice(0, 5).indexOf(cand[2]) < 0)) continue;
      // Full-token edit distance
      if (Math.abs(ft.length - cand.length) <= maxEdits) {
        const d = damerauLevenshtein(cand, ft, maxEdits);
        if (d <= maxEdits) {
          if (d === 1) return { multiplier: 0.58, exact: false, approximate: true };
          const mult = 0.42;
          if (mult > bestFuzzy) bestFuzzy = mult;
        }
      }
      // Prefix fuzzy for longer words (e.g. "гаредн" -> "gardena")
      if (ft.length > cand.length && cand.length >= 4) {
        const prefixSlice = ft.slice(0, cand.length);
        const d = damerauLevenshtein(cand, prefixSlice, 1);
        if (d <= 1) {
          const mult = 0.52;
          if (mult > bestFuzzy) bestFuzzy = mult;
        }
      }
    }
  }

  if (bestFuzzy > 0) {
    return { multiplier: bestFuzzy, exact: false, approximate: true };
  }

  return null;
}

function prepareFieldsForItem<T>(
  item: T,
  fields: readonly SearchField<T>[],
  shared?: Map<SearchField<T>, Map<string, PreparedFieldValue>>,
): PreparedFieldValue[] {
  const prepared: PreparedFieldValue[] = [];
  for (const field of fields) {
    const rawVal = field.value(item);
    if (rawVal === null || rawVal === undefined) continue;
    const parts = Array.isArray(rawVal)
      ? rawVal.filter((v): v is string => typeof v === "string" && v.trim().length > 0)
      : typeof rawVal === "string" && rawVal.trim().length > 0
        ? [rawVal]
        : [];
    if (parts.length === 0) continue;

    const joined = parts.join(" ");
    const pool = shared?.get(field);
    const existing = pool?.get(joined);
    if (existing) {
      existing.shared = true;
      prepared.push(existing);
      continue;
    }
    const norm = normalizeSearchText(joined);
    if (!norm) continue;
    const tokens = tokenizeSearch(norm);

    prepared.push({
      fieldName: field.name,
      weight: field.weight ?? 1,
      isCode: Boolean(field.isCode),
      norm,
      compact: foldHomoglyphs(norm).replace(NON_CODE_CHARS_RE, ""),
      tokens,
      latinTokens: null,
      shared: false,
    });
    if (pool && pool.size < 4096) pool.set(joined, prepared[prepared.length - 1]);
  }
  return prepared;
}

function evaluatePreparedItem<T>(
  item: T,
  preparedFields: readonly PreparedFieldValue[],
  pq: PreparedQuery,
  requireAllTokens: boolean,
): SearchMatch<T> | null {
  if (pq.tokens.length === 0) {
    return { item, score: 1, matchedFields: [], exact: true, approximate: false };
  }

  let totalScore = 0;
  let matchedCount = 0;
  let allExact = true;
  let anyApprox = false;
  const matchedFields = new Set<string>();

  // Whole-query exact/prefix bonus (e.g., exact SKU or exact phrase)
  for (const field of preparedFields) {
    if (field.isCode && pq.compact.length >= 2) {
      if (field.compact === pq.compact) {
        totalScore += field.weight * 25;
        matchedFields.add(field.fieldName);
      } else if (field.compact.startsWith(pq.compact)) {
        totalScore += field.weight * 12;
        matchedFields.add(field.fieldName);
      }
    }
    if (pq.norm.length >= 2) {
      if (field.norm === pq.norm) {
        totalScore += field.weight * 18;
        matchedFields.add(field.fieldName);
      } else if (field.norm.startsWith(pq.norm)) {
        totalScore += field.weight * 8;
        matchedFields.add(field.fieldName);
      } else if (pq.tokens.length > 1 && field.norm.includes(pq.norm)) {
        totalScore += field.weight * 5;
        matchedFields.add(field.fieldName);
      }
    }
    for (const flv of pq.fullLayoutVariants) {
      if (flv.length >= 2 && field.norm.includes(flv)) {
        totalScore += field.weight * 4;
        matchedFields.add(field.fieldName);
      }
    }
  }

  for (const qTok of pq.tokens) {
    let bestScore = 0;
    let bestField: string | null = null;
    let bestExact = false;
    let bestApprox = false;

    for (const field of preparedFields) {
      let hit = field.shared ? qTok.sharedScores.get(field) : undefined;
      if (hit === undefined) {
        hit = scoreTokenAgainstField(qTok, field);
        if (field.shared) qTok.sharedScores.set(field, hit);
      }
      if (!hit) continue;
      const weighted = field.weight * 10 * hit.multiplier;
      if (weighted > bestScore) {
        bestScore = weighted;
        bestField = field.fieldName;
        bestExact = hit.exact;
        bestApprox = hit.approximate;
      }
    }

    if (bestField === null) {
      if (requireAllTokens) return null;
      allExact = false;
    } else {
      matchedCount++;
      totalScore += bestScore;
      matchedFields.add(bestField);
      if (!bestExact) allExact = false;
      if (bestApprox) anyApprox = true;
    }
  }

  if (matchedCount === 0) return null;

  const coverageRatio = matchedCount / pq.tokens.length;
  totalScore *= coverageRatio * coverageRatio;

  return {
    item,
    score: Math.round(totalScore * 100) / 100,
    matchedFields: Array.from(matchedFields),
    exact: allExact && matchedCount === pq.tokens.length,
    approximate: anyApprox || matchedCount < pq.tokens.length,
  };
}

export function scoreRecord<T>(
  item: T,
  query: string,
  fields: readonly SearchField<T>[],
  requireAllTokens = true,
): SearchMatch<T> | null {
  const pq = prepareQuery(query);
  if (pq.tokens.length === 0) {
    return { item, score: 1, matchedFields: [], exact: true, approximate: false };
  }
  const preparedFields = prepareFieldsForItem(item, fields);
  return evaluatePreparedItem(item, preparedFields, pq, requireAllTokens);
}

export type SearchIndex<T> = {
  search: (
    query: string,
    options?: Omit<SearchOptions<T>, "fields">,
  ) => SearchMatch<T>[];
};

export function createSearchIndex<T>(
  items: readonly T[],
  fields: readonly SearchField<T>[],
): SearchIndex<T> {
  // Reuse identical values within a column. The per-query cache also remembers misses.
  const shared = new Map(fields.map(field => [field, new Map<string, PreparedFieldValue>()] as const));
  const entries = items.map((item) => ({
    item,
    fields: prepareFieldsForItem(item, fields, shared),
  }));

  return {
    search(query, options) {
      const pq = prepareQuery(query);
      const requireAll = options?.requireAllTokens ?? true;
      const allowPartialFallback = options?.allowPartialFallback ?? false;
      const tieBreaker = options?.tieBreaker;
      const limit = options?.limit;

      if (pq.tokens.length === 0) {
        const all = (limit === undefined ? entries : entries.slice(0, limit)).map((e) => ({
          item: e.item,
          score: 1,
          matchedFields: [] as string[],
          exact: true,
          approximate: false,
        }));
        return all;
      }

      const run = (strict: boolean): SearchMatch<T>[] => {
        const out: SearchMatch<T>[] = [];
        for (const entry of entries) {
          const hit = evaluatePreparedItem(entry.item, entry.fields, pq, strict);
          if (hit) out.push(hit);
        }
        out.sort((a, b) => {
          if (b.score !== a.score) return b.score - a.score;
          if (a.exact !== b.exact) return a.exact ? -1 : 1;
          if (a.approximate !== b.approximate) return a.approximate ? 1 : -1;
          return tieBreaker ? tieBreaker(a.item, b.item) : 0;
        });
        return limit !== undefined ? out.slice(0, limit) : out;
      };

      const strictHits = run(requireAll);
      if (strictHits.length > 0 || !requireAll || !allowPartialFallback || pq.tokens.length <= 1) {
        return strictHits;
      }
      return run(false);
    },
  };
}

export function searchRecords<T>(
  items: readonly T[],
  query: string,
  options: SearchOptions<T>,
): SearchMatch<T>[] {
  return createSearchIndex(items, options.fields).search(query, options);
}

/**
 * Returns sorted, merged UTF-16 character ranges in the original `text` that match `query`
 * (supporting case/diacritic/apostrophe/UK-RU folding, keyboard layout flips, and transliteration).
 */
export function getHighlightRanges(text: string, query: string): TextRange[] {
  if (!text || !query.trim()) return [];
  const pq = prepareQuery(query);
  if (pq.tokens.length === 0) return [];

  // Map each normalized character back to its original UTF-16 span in `text`
  const normChars: string[] = [];
  const origStarts: number[] = [];
  const origEnds: number[] = [];

  for (let i = 0; i < text.length; i++) {
    const ch = text[i];
    // Skip intra-word apostrophes so indices bridge cleanly across them
    if (
      /['’`ʼʹˈ]/.test(ch) &&
      i > 0 &&
      i < text.length - 1 &&
      /[a-z\u0400-\u04ff]/i.test(text[i - 1]) &&
      /[a-z\u0400-\u04ff]/i.test(text[i + 1])
    ) {
      continue;
    }
    const folded = foldChar(ch.normalize("NFKC").toLocaleLowerCase("uk"));
    for (let k = 0; k < folded.length; k++) {
      normChars.push(folded[k]);
      origStarts.push(i);
      origEnds.push(i + 1);
    }
  }

  const foldedText = normChars.join("");
  const rawRanges: TextRange[] = [];

  const needles = new Set<string>();
  for (const tok of pq.tokens) {
    if (tok.norm.length >= 1) needles.add(tok.norm);
    for (const v of tok.variants) if (v.length >= 2) needles.add(v);
    for (const lv of tok.layoutVariants) if (lv.length >= 2) needles.add(lv);
    for (const al of tok.aliasVariants) if (al.length >= 2) needles.add(al);
  }

  for (const needle of needles) {
    let idx = foldedText.indexOf(needle);
    while (idx !== -1) {
      const start = origStarts[idx];
      const end = origEnds[idx + needle.length - 1];
      if (start !== undefined && end !== undefined && end > start) {
        rawRanges.push({ start, end });
      }
      idx = foldedText.indexOf(needle, idx + 1);
    }
  }

  if (rawRanges.length === 0) return [];
  rawRanges.sort((a, b) => a.start - b.start || a.end - b.end);

  const merged: TextRange[] = [rawRanges[0]];
  for (let i = 1; i < rawRanges.length; i++) {
    const prev = merged[merged.length - 1];
    const cur = rawRanges[i];
    if (cur.start <= prev.end) {
      if (cur.end > prev.end) prev.end = cur.end;
    } else {
      merged.push({ ...cur });
    }
  }
  return merged;
}

/**
 * Hierarchy-aware category/group search.
 * Builds full ancestor breadcrumbs (cycle-safe), matches tokens across both node fields and ancestor paths,
 * and returns ranked matches + `visibleIds` (matches + their ancestors) so trees stay structurally intact.
 */
export function searchCategoryTree<T extends CategoryTreeNodeLike>(
  nodes: readonly T[],
  query: string,
  options?: {
    tieBreaker?: (a: T, b: T) => number;
    limit?: number;
  },
): CategoryTreeSearchResult<T> {
  const byId = new Map<string, T>();
  for (const node of nodes) {
    byId.set(node.id, node);
  }

  type Enriched = {
    item: T;
    ancestorIds: string[];
    ancestorNames: string[];
    breadcrumb: string;
    depth: number;
  };

  const enriched: Enriched[] = [];
  const breadcrumbById = new Map<string, string>();

  for (const node of nodes) {
    const ancestorIds: string[] = [];
    const ancestorNames: string[] = [];
    const visited = new Set<string>([node.id]);
    let curParentId = node.parentId ?? null;
    while (curParentId && !visited.has(curParentId)) {
      const parent = byId.get(curParentId);
      if (!parent) break;
      visited.add(parent.id);
      ancestorIds.unshift(parent.id);
      ancestorNames.unshift(parent.name);
      curParentId = parent.parentId ?? null;
    }
    const breadcrumb = ancestorNames.length > 0 ? ancestorNames.join(" / ") : "";
    breadcrumbById.set(node.id, breadcrumb);
    enriched.push({
      item: node,
      ancestorIds,
      ancestorNames,
      breadcrumb,
      depth: ancestorIds.length,
    });
  }

  const trimmed = query.trim();
  if (!trimmed) {
    const allIds = new Set(nodes.map((n) => n.id));
    return {
      matches: enriched.map((e) => ({
        item: e.item,
        score: 1,
        breadcrumb: e.breadcrumb,
        ancestorNames: e.ancestorNames,
        ancestorIds: e.ancestorIds,
        depth: e.depth,
      })),
      directMatchIds: allIds,
      visibleIds: allIds,
      breadcrumbById,
    };
  }

  const hits = searchRecords(enriched, trimmed, {
    fields: [
      { name: "code", weight: 10, isCode: true, value: (e) => e.item.code },
      { name: "name", weight: 9, value: (e) => e.item.name },
      { name: "slug", weight: 6, value: (e) => e.item.slug },
      { name: "path", weight: 5, value: (e) => e.ancestorNames },
      { name: "seo", weight: 3, value: (e) => [e.item.seoTitle, e.item.seoDescription] },
      { name: "description", weight: 2.5, value: (e) => e.item.description },
      { name: "extra", weight: 3, value: (e) => e.item.extra },
    ],
    tieBreaker: options?.tieBreaker
      ? (a, b) => options.tieBreaker!(a.item, b.item)
      : (a, b) => a.depth - b.depth || ukCompare(a.item.name, b.item.name),
    limit: options?.limit,
  });

  const directMatchIds = new Set<string>();
  const visibleIds = new Set<string>();
  const matches: CategoryTreeMatch<T>[] = hits.map((hit) => {
    directMatchIds.add(hit.item.item.id);
    visibleIds.add(hit.item.item.id);
    for (const aid of hit.item.ancestorIds) {
      visibleIds.add(aid);
    }
    return {
      item: hit.item.item,
      score: hit.score,
      breadcrumb: hit.item.breadcrumb,
      ancestorNames: hit.item.ancestorNames,
      ancestorIds: hit.item.ancestorIds,
      depth: hit.item.depth,
    };
  });

  return {
    matches,
    directMatchIds,
    visibleIds,
    breadcrumbById,
  };
}
