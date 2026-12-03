"""Windows 上で日英の実画面を撮影し、両マニュアルの図が揃ったときに差し替える。"""

# /// script
# requires-python = ">=3.12"
# dependencies = ["markdown>=3.7,<4", "beautifulsoup4>=4.12,<5", "pillow>=11,<14"]
# ///

from __future__ import annotations

import os
import re
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path
from urllib.parse import urlsplit

import markdown
from bs4 import BeautifulSoup
from PIL import Image


ROOT = Path(__file__).resolve().parents[1]
MANUALS = {"ja": ("manual.ja.md", "ja-JP"), "en": ("manual.md", "en-US")}
SHARED = {"img/header.jpg", "img/allow_zoneid3.png"}


def referenced_images(docs: Path, lang: str, manual: str) -> set[str]:
    body = markdown.markdown((docs / manual).read_text(encoding="utf-8"))
    names = set()
    for img in BeautifulSoup(body, "html.parser").find_all("img"):
        src = img["src"]
        if urlsplit(src).netloc or src in SHARED:
            continue
        match = re.fullmatch(rf"img/manual/{lang}/([a-z0-9-]+\.png)", src)
        if not match:
            raise ValueError(f"{manual}: 撮影言語・画像パスを確認してください: {src}")
        names.add(match[1])
    if not names:
        raise ValueError(f"{manual}: 撮影対象がありません。")
    return names


def validate_images(folder: Path, expected: set[str]) -> None:
    actual = {p.name for p in folder.iterdir()}
    if actual != expected:
        raise ValueError(f"{folder.name}: 不足 {sorted(expected - actual)} / 参照なし {sorted(actual - expected)}")
    for name in sorted(expected):
        with Image.open(folder / name, formats=["PNG"]) as image:
            image.load()
            darkest, lightest = image.convert("L").getextrema()
            if darkest == lightest:
                raise ValueError(f"{folder.name}/{name}: 画面が単色です。")


def update(root: Path) -> None:
    docs = root / "docs"
    references = {lang: referenced_images(docs, lang, name) for lang, (name, _) in MANUALS.items()}
    if references["ja"] != references["en"]:
        raise ValueError(f"マニュアル間の撮影対象が異なります: {sorted(references['ja'] ^ references['en'])}")
    project = root / "tools" / "BeMusicSeeker.ManualImages"
    subprocess.run(["dotnet", "build", str(project), "-c", "Release", "-p:Platform=x64", "--nologo"], cwd=root, check=True)
    exe = project / "bin" / "x64" / "Release" / "net10.0-windows" / "BeMusicSeeker.ManualImages.exe"

    # ステージと公開先を同じボリュームに置く。途中の言語や旧ファイルを今回の生成物に混ぜない。
    scratch = root / ".tmp"
    scratch.mkdir(exist_ok=True)
    work = Path(tempfile.mkdtemp(dir=scratch, prefix="manual-images-"))
    staged = work / "manual"
    previous = work / "previous"
    destination = docs / "img" / "manual"
    published = False
    try:
        for lang, (_, culture) in MANUALS.items():
            print(f"{culture} の撮影", flush=True)
            # 子を期限で停止しても、親が撮影プロファイルを work と一緒に回収できるようにする。
            subprocess.run([str(exe), culture, str(staged / lang)], cwd=work, check=True, timeout=300,
                           env={**os.environ, "BMS_TEST_RUN_ROOT": str(work)})
            validate_images(staged / lang, references[lang])
        if destination.exists():
            destination.rename(previous)
        try:
            staged.rename(destination)
            published = True
        except OSError:
            if previous.exists():
                previous.rename(destination)
            raise
    finally:
        if not published and previous.exists():
            print(f"旧画像を保存しています: {previous}", file=sys.stderr)
        else:
            # 公開後の片付けでは更新結果を変えず、撮影失敗時も元のエラーを報告する。
            try:
                shutil.rmtree(work)
            except OSError as error:
                print(f"作業フォルダを削除できませんでした: {work} ({error})", file=sys.stderr)
    print(f"日英各 {len(references['ja'])} 枚を更新しました。")


if __name__ == "__main__":
    update(ROOT)
