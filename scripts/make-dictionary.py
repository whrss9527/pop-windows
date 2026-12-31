"""用 Python 3 生成随 Pop 分发的英汉常用词库。参数是 ECDICT 原始 CSV。

https://raw.githubusercontent.com/skywind3000/ECDICT/39cfb9672c0906b63569e0453c2e6abfb9ab182a/ecdict.csv
许可见 src/Pop.Core/Dictionary/ECDICT-LICENSE.txt。只取词头、音标和中文释义。
"""
import csv
import hashlib
from collections import defaultdict
from pathlib import Path
import sys
from zipfile import ZipFile, ZipInfo, ZIP_DEFLATED

source = Path(sys.argv[1])
if hashlib.sha256(source.read_bytes()).hexdigest() != "d1ecbdf9ee2b920afb6f430ca6b6bb9f559588cf0dff86e04bd255f9390843cc":
    sys.exit("请使用脚本顶部注明的 ECDICT 版本")
buckets = defaultdict(list)
with source.open(encoding="utf-8", newline="") as data:
    for row in csv.DictReader(data):
        word = row["word"]
        meaning = row["translation"].strip()
        if not meaning or not word or len(word) > 60 or not word[0].isascii() or not word[0].isalpha():
            continue
        # 保留常用词、考试词汇、短缩写和常用计算机术语。
        if not (int(row["bnc"] or 0) > 0 or int(row["frq"] or 0) > 0 or row["tag"]
                or row["oxford"] or row["collins"] or (len(word) <= 6 and word.isupper())
                or ("[计]" in meaning and len(word) <= 20)):
            continue
        fields = [word, row["phonetic"], meaning]
        if any(c in value for value in fields for c in "\t\r\n"):
            continue
        key = word[:2].lower()
        if len(key) < 2 or not key[1].isascii() or not key[1].isalpha():
            key = key[0]
        buckets[key].append("\t".join(fields))
target = Path(__file__).resolve().parents[1] / "src/Pop.Core/Dictionary/English.dat"
with ZipFile(target, "w") as archive:
    for key, lines in sorted(buckets.items()):
        archive.writestr(ZipInfo(key), "\n".join(sorted(lines)), ZIP_DEFLATED, compresslevel=9)
print(sum(map(len, buckets.values())), target.stat().st_size)
