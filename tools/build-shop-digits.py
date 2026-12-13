"""Rebuild storefront digits after upgrading @fontsource/jetbrains-mono.

Run from the repository root with fonttools 4.69.1 and brotli 1.2.1.
"""
from pathlib import Path
from shutil import copyfile

from fontTools import subset
from fontTools.ttLib import TTFont

root = Path(__file__).resolve().parents[1]
source = root / "web/node_modules/@fontsource/jetbrains-mono"
dest = root / "web/apps/shop/src/app/fonts"
dest.mkdir(exist_ok=True)
copyfile(source / "LICENSE", dest / "OFL.txt")

digits = range(48, 58)
for weight in (400, 500, 600, 700):
    font = TTFont(source / f"files/jetbrains-mono-latin-{weight}-normal.woff2", recalcTimestamp=False)
    metrics = [font["hmtx"][font.getBestCmap()[cp]] for cp in digits]
    family = "PoliValko Store Digits"
    subsetter = subset.Subsetter()
    subsetter.populate(unicodes=digits)
    subsetter.subset(font)
    for record in font["name"].names:
        names = {1: family, 3: f"{family} {weight}", 4: f"{family} {weight}",
                 6: f"PoliValkoStoreDigits-{weight}", 16: family}
        if record.nameID in names:
            record.string = names[record.nameID].encode(record.getEncoding())
    out = dest / f"digits-{weight}.woff2"
    font.save(out)
    with TTFont(out) as result:
        assert set(result.getBestCmap()) == set(digits)
        assert [result["hmtx"][result.getBestCmap()[cp]] for cp in digits] == metrics
    print(weight, out.stat().st_size, "bytes, metrics verified")
