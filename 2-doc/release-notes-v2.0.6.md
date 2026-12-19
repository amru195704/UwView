*日本語 ｜ [English](#uwview-v206--fixed-star-english)*

## UwView v2.0.6 — Fixed Star

（前の版は v2.0.5 “Fixed Star” です → [v2.0.5](https://github.com/amru195704/UwView/releases/tag/v2.0.5)）

### 🔗 案内とリンク

- **アプリと uvf で、UwView にない機能の案内を「UwVGrep（追加機能）」に替えました**（前は「有料版（UwView Pro）」）。たとえば「-uniq は UwVGrep（追加機能）の機能です」、圧縮ファイルを開く窓の「UwVGrep で開く」、Word・Excel・PDF・zip・pbf の案内です。
- 起動の案内の「UwView Pro を見る」を「UwVGrep を見る」にし、UwVGrep の紹介ページ（https://tech.y42u.net/uwvgrep/）を開くようにしました。支援の案内の文も UwVGrep に合わせました。
- 「デスクトップ版を入手」のリンク先を、ダウンロードのページの UwView の節（https://tech.y42u.net/download/#uwview）に替えました。

### ⌨️ コマンド（uvf）

- **`uvf --version` の 1 行目を、Uw シリーズのほかのコマンドと同じ形にしました。** 製品名が入り、`uvf (UwView) 2.0.6 (build 年.月.日.時)` と出ます（前は `uvf 2.0.5 (build …)`）。
  - **版数は 2 つ目の語から 3 つ目の語に変わりました。** v1.7.3.7 のときに「版数は 2 つ目の語なので、版数を読むスクリプトはそのまま使えます」とお知らせしていました。1 行目の 2 つ目の語で版数を読んでいるスクリプトは、直してください。
  - 例: `uvf --version | head -1 | awk '{print $3}'`
  - `-version`・`--Version` も同じ行を出します。2 行目以降（支援の案内）は変わりません。

### 📥 インストール・ダウンロード

```bash
brew install --cask amru195704/uwview/uwview     # Mac（更新は brew upgrade --cask uwview）
scoop install uwview                             # Windows（更新は scoop update uwview）
sudo snap install uwview                         # Linux（更新は snap refresh uwview）
```

手で入れる場合は、このページの下の **Assets** から取ってください。
- Mac は dmg です（Apple シリコン〈M1〜M4〉用の `arm64`・Intel 用の `x64`）。
- Windows は zip です（`x64`・`arm64`）。
- Linux は tar.gz です（`x86_64`・`aarch64`）。

チェックサムは `SHA256SUMS-2.0.6.txt` にあります。

```
（配布物を作った後に入れる）
```

> **配布は GitHub Releases が元です。** Homebrew・Scoop・Snap も、ここのファイルを使います（Homebrew と Scoop は SHA256 を照合します）。操作説明とお知らせは blog サイト（https://uvp.y42u.net/）に載せています。

---

**支援について**: UwView は今後も無料です。続いてほしいと思っていただけたら [GitHub Sponsors](https://github.com/sponsors/amru195704) からどうぞ（任意です）。不具合の報告や、手元の巨大ファイルで測った結果も助かります → [Issues](https://github.com/amru195704/UwView/issues)。

---

## UwView v2.0.6 — Fixed Star (English)

*[日本語](#uwview-v206--fixed-star) ｜ English*

(The previous release is v2.0.5 "Fixed Star" → [v2.0.5](https://github.com/amru195704/UwView/releases/tag/v2.0.5))

### 🔗 Messages and links

- **In the app and in uvf, messages about features UwView does not have now point to "UwVGrep (add-on features)"** (before: "the paid edition, UwView Pro"). For example "-uniq is an add-on feature of UwVGrep", "Open with UwVGrep" in the window for compressed files, and the messages for Word, Excel, PDF, zip and pbf files.
- "See UwView Pro" in the startup notice is now "See UwVGrep" and opens the UwVGrep page (https://tech-en.y42u.net/uwvgrep/). The support message now names UwVGrep as well.
- "Get the desktop version" now opens the UwView section of the download page (https://tech-en.y42u.net/download/#uwview).

### ⌨️ Command line (uvf)

- **The first line of `uvf --version` now has the same form as the other Uw series commands.** It includes the product name: `uvf (UwView) 2.0.6 (build yy.MM.dd.HH)` (before: `uvf 2.0.5 (build …)`).
  - **The version is now the third word, not the second.** In v1.7.3.7 we said that the version stays the second word, so scripts that read it keep working. If a script reads the version as the second word of the first line, please update it.
  - Example: `uvf --version | head -1 | awk '{print $3}'`
  - `-version` and `--Version` print the same line. The lines after the first (the support message) have not changed.

### 📥 Install / download

```bash
brew install --cask amru195704/uwview/uwview     # Mac (update: brew upgrade --cask uwview)
scoop install uwview                             # Windows (update: scoop update uwview)
sudo snap install uwview                         # Linux (update: snap refresh uwview)
```

To install by hand, get the files from **Assets** below.
- The Mac builds are dmg files (`arm64` for Apple silicon, `x64` for Intel).
- The Windows builds are zip files (`x64`, `arm64`).
- The Linux builds are tar.gz files (`x86_64`, `aarch64`).

Checksums are in `SHA256SUMS-2.0.6.txt`.

```
(to be filled in after the files are built)
```

> **GitHub Releases is the source of the downloads.** Homebrew, Scoop and Snap use the same files (Homebrew and Scoop verify SHA256).

---

**Supporting UwView**: UwView stays free. If you would like it to keep going, you can support it via [GitHub Sponsors](https://github.com/sponsors/amru195704) (optional). Bug reports and measurements from your own huge files help too → [Issues](https://github.com/amru195704/UwView/issues).
