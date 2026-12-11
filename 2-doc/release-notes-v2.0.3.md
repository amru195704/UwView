*日本語 ｜ [English](#uwview-v203--fixed-star-english)*

## UwView v2.0.3 — Fixed Star

（前の版は v2.0.2 “Fixed Star” です → [v2.0.2](https://github.com/amru195704/UwView/releases/tag/v2.0.2)）

### ⚙️ 設定ファイル

- **設定ファイル（settings.json）が壊れていると、UwView が既定の設定で上書きし、元の中身が知らせもなく消えていました。** 書く前に、壊れたファイルを同じフォルダの `settings.json.corrupt-<日時>` に写して残します。窓の上の帯で 1 回知らせます。
- 設定ファイルの中身が JSON として読めても、値の種類が違う（数の所に文字がある など）ときも、同じように元の中身を残してから書きます。
- 権限などで読めない設定ファイルには書きません（元のまま残ります）。
- 設定を保存できなかったとき、黙らずに本文の上の帯で知らせます。保存し直せたら帯は閉じます。変えた設定は、その起動の間は効きます。
- `uvf --tune --apply` の設定の書き込みも同じ作りです。

### 📥 インストール・ダウンロード

```bash
brew install --cask amru195704/uwview/uwview     # Mac（更新は brew upgrade --cask uwview）
scoop install uwview                             # Windows（更新は scoop update uwview）
sudo snap install uwview                         # Linux（更新は snap refresh uwview）
```

手で入れる場合は、このページの下の **Assets** から取ってください。Mac は dmg（Apple シリコン〈M1〜M4〉用の `arm64`・Intel 用の `x64`）、Windows は zip（`x64`・`arm64`）、Linux は tar.gz（`x86_64`・`aarch64`）です。チェックサムは `SHA256SUMS-2.0.3.txt` にあります。

```
89ce0f9b8f6622597b6cf2daca11f7bef39ab661ca6cd7c1d17ca25941111f5c  UwView-2.0.3-linux-aarch64.tar.gz
0f0b4618a88941c22720ac4b2e9d6995ab59adc52364f3b09c29ed2f42a99b14  UwView-2.0.3-linux-x86_64.tar.gz
c0d70cabeaae3bfd7ace0636493cdb4ffa7e940bcb6bd01e24837869de32f161  UwView-2.0.3-mac-arm64.dmg
cf8cf9484f94951dbe13f9264ba0b7a0d7a852183e2452f3cdddc85b55c7467a  UwView-2.0.3-mac-x64.dmg
6f9deb9f21b6be4dc5ae1e40008486629a45f6a19a3e7a95b255a7a67ce5552e  UwView-2.0.3-win-arm64.zip
e6ccc1b55d97c2c1de4d67b6167b5dfcf4b5fd6222e55ec4ed3024dd32e9b291  UwView-2.0.3-win-x64.zip
（2026-12-11 作成。macOS 版は署名・公証済み。ビルド番号はすべて 26.12.11.13（日本時間）です）
```

> **配布は GitHub Releases が元です。** Homebrew・Scoop・Snap も、ここのファイルを使います（Homebrew と Scoop は SHA256 を照合します）。操作説明とお知らせは blog サイト（https://uvp.y42u.net/）に載せています。

---

**支援について**: UwView は今後も無料です。続いてほしいと思っていただけたら [GitHub Sponsors](https://github.com/sponsors/amru195704) からどうぞ（任意です）。不具合の報告や、手元の巨大ファイルで測った結果も助かります → [Issues](https://github.com/amru195704/UwView/issues)。

---

## UwView v2.0.3 — Fixed Star (English)

*[日本語](#uwview-v203--fixed-star) ｜ English*

(The previous release is v2.0.2 "Fixed Star" → [v2.0.2](https://github.com/amru195704/UwView/releases/tag/v2.0.2))

### ⚙️ Settings file

- **When the settings file (settings.json) was broken, UwView wrote the default settings over it, and its contents were lost without a word.** Before writing, it now copies the broken file to `settings.json.corrupt-<time>` in the same folder, and tells you once in the bar at the top of the window.
- When the file is valid JSON but a value has the wrong type (text where a number belongs, and so on), the original contents are kept the same way before writing.
- A settings file that cannot be read (for example because of its permissions) is not written to; it stays as it is.
- When the settings cannot be saved, UwView now tells you in the bar above the text instead of failing silently. The bar closes once a later save succeeds. Your changes still apply until you quit.
- `uvf --tune --apply` writes the settings the same way.

### 📥 Install / download

```bash
brew install --cask amru195704/uwview/uwview     # Mac (update: brew upgrade --cask uwview)
scoop install uwview                             # Windows (update: scoop update uwview)
sudo snap install uwview                         # Linux (update: snap refresh uwview)
```

To install by hand, get the files from **Assets** below. The Mac builds are dmg files (`arm64` for Apple silicon, `x64` for Intel), Windows builds are zip files (`x64`, `arm64`) and Linux builds are tar.gz files (`x86_64`, `aarch64`). Checksums are in `SHA256SUMS-2.0.3.txt`.

```
89ce0f9b8f6622597b6cf2daca11f7bef39ab661ca6cd7c1d17ca25941111f5c  UwView-2.0.3-linux-aarch64.tar.gz
0f0b4618a88941c22720ac4b2e9d6995ab59adc52364f3b09c29ed2f42a99b14  UwView-2.0.3-linux-x86_64.tar.gz
c0d70cabeaae3bfd7ace0636493cdb4ffa7e940bcb6bd01e24837869de32f161  UwView-2.0.3-mac-arm64.dmg
cf8cf9484f94951dbe13f9264ba0b7a0d7a852183e2452f3cdddc85b55c7467a  UwView-2.0.3-mac-x64.dmg
6f9deb9f21b6be4dc5ae1e40008486629a45f6a19a3e7a95b255a7a67ce5552e  UwView-2.0.3-win-arm64.zip
e6ccc1b55d97c2c1de4d67b6167b5dfcf4b5fd6222e55ec4ed3024dd32e9b291  UwView-2.0.3-win-x64.zip
(Built 2026-12-11. The macOS builds are signed and notarized. All build numbers are 26.12.11.13, Japan time.)
```

> **GitHub Releases is the source of the downloads.** Homebrew, Scoop and Snap use the same files (Homebrew and Scoop verify SHA256).

---

**Supporting UwView**: UwView stays free. If you would like it to keep going, you can support it via [GitHub Sponsors](https://github.com/sponsors/amru195704) (optional). Bug reports and measurements from your own huge files help too → [Issues](https://github.com/amru195704/UwView/issues).
