"""マニュアル本文を使い、撮影画像を公開する条件を検証する。"""

import errno
import os
import re
import runpy
import shutil
import subprocess
import tempfile
import unittest
from contextlib import contextmanager, redirect_stderr
from io import BytesIO, StringIO
from pathlib import Path
from unittest.mock import patch

from PIL import Image


ROOT = Path(__file__).resolve().parents[2]
RETIRED_IMAGE = "retired-image.png"
update_manual_images = runpy.run_path(str(ROOT / "scripts/update-manual-images.py"))["update"]


def sample_png(shade: int) -> bytes:
    with Image.new("L", (2, 2), shade) as image, BytesIO() as output:
        image.putpixel((0, 0), 255)
        image.save(output, format="PNG")
        return output.getvalue()


class ManualImageUpdateTests(unittest.TestCase):
    def setUp(self):
        self.root = Path(self.enterContext(tempfile.TemporaryDirectory()))
        docs = self.root / "docs"
        docs.mkdir()
        self.destination = docs / "img/manual"
        self.captures = {}
        self.original = {}
        for culture, manual, shade in [("ja-JP", "manual.ja.md", 20), ("en-US", "manual.md", 40)]:
            source = ROOT / "docs" / manual
            shutil.copyfile(source, docs / manual)
            references = re.findall(
                r"!\[[^\]\n]*\]\((img/manual/[^\s)]+\.png)\)",
                source.read_text(encoding="utf-8"),
            )
            self.assertTrue(references, manual)
            photos = [Path(path).relative_to("img/manual") for path in references]
            self.captures[culture] = dict.fromkeys(photos, sample_png(shade))
            old_png = sample_png(shade + 100)
            self.original.update(dict.fromkeys(photos, old_png))
            self.original[photos[0].parent / RETIRED_IMAGE] = old_png

        for path, content in self.original.items():
            file = self.destination / path
            file.parent.mkdir(parents=True, exist_ok=True)
            file.write_bytes(content)

    def image_files(self, folder):
        return {
            path.relative_to(folder): path.read_bytes()
            for path in folder.rglob("*")
            if path.is_file()
        }

    def update(self, failure=None):
        captured = set()

        def run(command, *, cwd, check=False, timeout=None, env=None, **_):
            if command[0] == "dotnet":
                return subprocess.CompletedProcess(command, 0)
            executable, culture, output = command
            self.assertEqual(Path(executable).name, "BeMusicSeeker.ManualImages.exe")
            self.work = Path(cwd)
            photos = self.captures[culture].copy()
            if captured:
                first_photo = next(iter(photos))
                if failure == "missing":
                    del photos[first_photo]
                elif failure == "invalid":
                    photos[first_photo] = b"broken image"
                elif failure == "process":
                    photos = {first_photo: photos[first_photo]}
            folder = Path(output)
            self.staged = folder.parent
            folder.mkdir(parents=True)
            for path, content in photos.items():
                (folder / path.name).write_bytes(content)
            if captured and failure == "timeout" and timeout is not None:
                self.assertIn("BMS_TEST_RUN_ROOT", env or {})
                profile_root = Path(env["BMS_TEST_RUN_ROOT"]).resolve()
                self.assertTrue(profile_root.is_relative_to(self.work.resolve()))
                self.child_profile = Path(tempfile.mkdtemp(dir=profile_root))
                (self.child_profile / "settings.json").write_text("{}", encoding="utf-8")
                raise subprocess.TimeoutExpired(command, timeout)
            exit_code = 1 if captured and failure in {"process", "after_output"} else 0
            result = subprocess.CompletedProcess(command, exit_code)
            if check:
                result.check_returncode()
            captured.add(culture)
            return result

        with patch.object(subprocess, "run", side_effect=run):
            update_manual_images(self.root)

    @contextmanager
    def reject_renames(self, blocked):
        rename = os.rename
        rejected = []

        def rename_unless_blocked(source, target, *args, **kwargs):
            if blocked(Path(source), Path(target)):
                rejected.append(Path(source))
                raise PermissionError(errno.EACCES, "injected rename failure", source)
            return rename(source, target, *args, **kwargs)

        with patch.object(os, "rename", new=rename_unless_blocked):
            yield rejected
        self.assertTrue(rejected, "指定した移動処理に到達しませんでした")

    @contextmanager
    def expect_cleanup_warning(self, operation, blocked):
        remove = getattr(os, operation)

        def remove_unless_blocked(path, *args, **kwargs):
            if blocked(Path(path)):
                raise PermissionError(errno.EACCES, "injected cleanup failure", path)
            return remove(path, *args, **kwargs)

        with patch.object(os, operation, side_effect=remove_unless_blocked), redirect_stderr(StringIO()) as stderr:
            yield

        self.assertTrue(self.work.is_dir())
        self.assertIn(str(self.work), stderr.getvalue())

    def assert_captures_published(self):
        expected = self.captures["ja-JP"] | self.captures["en-US"]
        self.assertEqual(self.image_files(self.destination), expected)

    def test_failed_capture_preserves_both_languages(self):
        # 片方の撮影が終わり、次の言語の途中で異常終了しても、公開済みの両言語の画像を保持する。
        with self.assertRaises(subprocess.CalledProcessError):
            self.update(failure="process")
        self.assertEqual(self.image_files(self.destination), self.original)

    def test_failed_capture_after_all_images_preserves_both_languages(self):
        # 両言語の正常なPNGがすべて揃っても、最後の撮影プロセスが異常終了したら旧画像を保持する。
        with self.assertRaises(subprocess.CalledProcessError):
            self.update(failure="after_output")
        self.assertEqual(self.image_files(self.destination), self.original)

    def test_capture_timeout_removes_child_profile_and_preserves_both_languages(self):
        # 子がプロファイルを残して時間切れになったら、親がその領域を回収し、日英の旧画像を保持する。
        with self.assertRaises(subprocess.TimeoutExpired):
            self.update(failure="timeout")
        self.assertFalse(self.child_profile.is_relative_to(self.staged))
        self.assertFalse(self.child_profile.exists())
        self.assertEqual(self.image_files(self.destination), self.original)

    def test_missing_capture_preserves_both_languages(self):
        # 必要な一枚が今回の撮影結果に欠ける場合、旧画像で穴を埋めず更新全体を拒否する。
        with self.assertRaises(ValueError):
            self.update(failure="missing")
        self.assertEqual(self.image_files(self.destination), self.original)

    def test_invalid_capture_preserves_both_languages(self):
        # 必要な名前が揃っていても、読み込めないPNGが一枚あれば更新全体を拒否する。
        with self.assertRaises((OSError, ValueError)):
            self.update(failure="invalid")
        self.assertEqual(self.image_files(self.destination), self.original)

    def test_failed_backup_keeps_both_languages_in_place(self):
        # 旧画像を退避できなければ更新に失敗し、公開先に両言語の旧画像一式が残る。
        with self.reject_renames(lambda source, target: source == self.destination):
            with self.assertRaises(PermissionError):
                self.update()
        self.assertEqual(self.image_files(self.destination), self.original)

    def test_failed_publication_restores_both_languages(self):
        # 旧画像の退避後に新画像の配置が失敗したら、更新失敗を伝え、両言語の旧画像を公開先に戻す。
        def block_publication(source, target):
            return source == self.staged and target == self.destination and not target.exists()

        with self.reject_renames(block_publication):
            with self.assertRaises(PermissionError):
                self.update()
        self.assertEqual(self.image_files(self.destination), self.original)

    def test_failed_restoration_reports_saved_images(self):
        # 新画像の配置と旧画像の復元がともに拒まれた場合、両言語の旧画像を退避先に残し、その場所を知らせる。
        with self.reject_renames(lambda source, target: target == self.destination) as rejected:
            with redirect_stderr(StringIO()) as stderr, self.assertRaises(PermissionError):
                self.update()
        self.assertEqual(len(rejected), 2)
        staged, backup = rejected
        self.assertEqual(staged, self.staged)
        self.assertFalse(self.destination.exists())
        self.assertEqual(self.image_files(backup), self.original)
        self.assertRegex(stderr.getvalue(), rf"{re.escape(str(backup))}(?=\s|$)")

    def test_complete_capture_replaces_both_languages(self):
        # 日英の撮影が揃ったら、その内容で両方を入れ替え、本文から参照されなくなった画像も除去する。
        self.update()
        self.assert_captures_published()

    def test_failed_old_image_removal_keeps_update_successful(self):
        # 公開後に旧画像の削除が拒まれても、残った場所を知らせ、日英の新画像を保持して成功する。
        with self.expect_cleanup_warning("unlink", lambda path: path.name == RETIRED_IMAGE):
            self.update()
        self.assert_captures_published()

    def test_failed_work_directory_removal_keeps_update_successful(self):
        # 公開後に作業フォルダ自体を削除できなくても、残った場所を知らせ、日英の新画像を保持して成功する。
        with self.expect_cleanup_warning("rmdir", lambda path: path == self.work):
            self.update()
        self.assert_captures_published()

    def test_failed_cleanup_preserves_capture_error(self):
        # 撮影と後片付けの両方に失敗したら、残った場所を知らせ、元の撮影エラーと公開済み画像を保持する。
        with self.expect_cleanup_warning("rmdir", lambda path: path == self.work):
            with self.assertRaises(subprocess.CalledProcessError):
                self.update(failure="process")
        self.assertEqual(self.image_files(self.destination), self.original)
