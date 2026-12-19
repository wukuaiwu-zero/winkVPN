"""Refresh the bundled WOFF2 files only when updating fonts or character coverage.

Install fonttools[woff] and run this script with these two files as arguments:
https://github.com/rsms/inter/raw/v4.1/docs/font-files/InterVariable.woff2
https://github.com/adobe-fonts/source-han-sans/raw/a4f7cf94edfb9d7ffbdfc4841de276358bd7e0f2/Variable/WOFF2/TTF/Subset/SourceHanSansCN-VF.ttf.woff2
Keep the corresponding OFL notices under web/fonts.
"""

import sys
from pathlib import Path

from fontTools import subset
from fontTools.ttLib import TTFont

root = Path(__file__).resolve().parents[2]
web = root / "windows/web"


def export(source, family, characters):
    font = TTFont(source, recalcTimestamp=False)
    options = subset.Options()
    options.name_IDs = ["*"]
    options.layout_features += ["tnum"]
    subsetter = subset.Subsetter(options)
    subsetter.populate(unicodes=characters)
    subsetter.subset(font)
    # Give modified fonts their own names and retain the upstream copyright.
    original = font["name"].getDebugName(6).split("-")[0]
    postscript = family.replace(" ", "")
    for record in font["name"].names:
        if record.nameID in (1, 4, 16):
            record.string = family
        elif record.nameID in (3, 6, 25) or record.nameID >= 256:
            record.string = record.toUnicode().replace(original, postscript)
    font.save(web / "fonts" / (family.lower().replace(" ", "-") + ".woff2"))


inter, han = sys.argv[1:]
export(inter, "Wink Latin", set(range(32, 256)) | set(range(0x2000, 0x2300)))
# GB 2312 level 1 covers common node names. Include less common UI characters too.
chars = set()
for row in range(0xB0, 0xD8):
    for col in range(0xA1, 0xFA if row == 0xD7 else 0xFF):
        chars.add(ord(bytes([row, col]).decode("gb2312")))
for pattern in ("windows/web/index.html", "windows/web/js/*.js", "windows/**/*.go", "core/**/*.go"):
    for path in root.glob(pattern):
        chars.update(ord(c) for c in path.read_text(encoding="utf-8") if ord(c) >= 0x3000)
export(han, "Wink Han", chars)
