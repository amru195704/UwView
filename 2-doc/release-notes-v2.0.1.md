*日本語 ｜ [English](#uwview-v201--fixed-star-english)*

## UwView v2.0.1 — Fixed Star

（前の版は v2.0.0 “Fixed Star” です → [v2.0.0](https://github.com/amru195704/UwView/releases/tag/v2.0.0)）

### 🔤 画面の文字の見え方を直しました

- **日本語と数字・英字が混ざった行で、数字・英字が上にずれて見えていました。** 本文（ログ）とコマンドラインの欄に、日本語も持つ等幅の字体（Noto Sans Mono CJK JP）を同梱して使うようにしました。パソコンに入っている字体によらず、どの OS でも同じ字で、基準線をそろえて表示します。
- メニュー・ボタンなど画面の文字も、日本語を持つ字体を先に使うようにして、数字・英字のずれをなくしました。
- 設定で本文のフォントを選んでいる場合は、これまでどおり選んだフォントが優先です。
- 字体を同梱したため、配布物が少し大きくなっています。

### 🐧 Linux

- **`uvf`（コマンド）が古めの Linux でも動くようになりました。** v2.0.0 の `uvf` は glibc 2.38 以上が必要で、Ubuntu 22.04 などでは起動しませんでした。今回から glibc 2.34 以上（Ubuntu 22.04・Debian 12・RHEL 9 系以降）で動きます。
- 画面（DISPLAY）の無い環境で UwView を起動したとき、エラーの詳細を出して落ちていました。画面の無い所では `uvf` を使うよう案内して終わります。
- `~/.config` フォルダが無い環境で、設定を**今いるフォルダ**に読み書きしていました。ホームフォルダの下（`~/.config`）を使うようにしました。ホームフォルダが決められないときは、その旨を出して終わります。

### 🪟 Windows (ARM64)

- **xz・lzma・zstd の展開ライブラリ（liblzma・libzstd）を入れました。** v2.0.0 までの Windows (ARM64) 版では、xz・lzma・zst のファイルは開けましたが、Windows (x64) 版より遅くなっていました。今回から x64 版と同じ展開ライブラリを使います。

### 📄 ライセンス表示

- 同梱しているオープンソースの部品の著作権表示とライセンスの全文を、配布物の `third-party` フォルダに入れました（一覧は `third-party/THIRD-PARTY-NOTICES.txt`）。

### 📥 インストール・ダウンロード

```bash
brew install --cask amru195704/uwview/uwview     # Mac（更新は brew upgrade --cask uwview）
scoop install uwview                             # Windows（更新は scoop update uwview）
sudo snap install uwview                         # Linux（更新は snap refresh uwview）
```

手で入れる場合は、このページの下の **Assets** から取ってください。Mac は dmg（Apple シリコン〈M1〜M4〉用の `arm64`・Intel 用の `x64`）、Windows は zip（`x64`・`arm64`）、Linux は tar.gz（`x86_64`・`aarch64`）です。チェックサムは `SHA256SUMS-2.0.1.txt` にあります。

```
ed572b17e33167286768b4ade915d4c5470abc74c61bae1ba824d49e6b2947f2  UwView-2.0.1-linux-aarch64.tar.gz
976a6bee13b25240cc35e1600041c5a608741d2e89fe23fe6fa4bbc37b0c4a9f  UwView-2.0.1-linux-x86_64.tar.gz
f6af775d4077c674ae93c40c6c038a195a7711bd79fe249599a87ed0ffd417be  UwView-2.0.1-mac-arm64.dmg
135dacc6a4f7b2ff667e0d80d1be92dfe9e60d5223768021746f66d43ef20b72  UwView-2.0.1-mac-x64.dmg
7f984f1f9d0885eb2e40bc9e7a1e2c1660370a3e1faffd430b59f240634d1a79  UwView-2.0.1-win-arm64.zip
ae0699243ec0342663b2414446808a3588dec1e7bc420e8a131d70f651ccab70  UwView-2.0.1-win-x64.zip
（2026-12-06 作成。macOS 版は署名・公証済み。ビルド番号はすべて 26.12.06.21（日本時間）です）
```

> **配布は GitHub Releases が元です。** Homebrew・Scoop・Snap も、ここのファイルを使います（Homebrew と Scoop は SHA256 を照合します）。操作説明とお知らせは blog サイト（https://uvp.y42u.net/）に載せています。

---

**支援について**: UwView（無料版）は今後も無料です。続いてほしいと思っていただけたら [GitHub Sponsors](https://github.com/sponsors/amru195704) からどうぞ（任意です）。不具合の報告や、手元の巨大ファイルで測った結果も助かります → [Issues](https://github.com/amru195704/UwView/issues)。会社でお使いなら [UwView Pro](https://uvp.y42u.net/pro/) の購入が支援になります。

---

## UwView v2.0.1 — Fixed Star (English)

*[日本語](#uwview-v201--fixed-star) ｜ English*

(The previous release is v2.0.0 "Fixed Star" → [v2.0.0](https://github.com/amru195704/UwView/releases/tag/v2.0.0))

### 🔤 Text display fixed

- **In lines that mix Japanese with digits or Latin letters, the digits and letters looked shifted upward.** The log view and the command-line field now use a bundled monospaced font that also covers Japanese (Noto Sans Mono CJK JP). Text is drawn with the same font and an aligned baseline on every OS, whatever fonts are installed.
- Menus, buttons and other UI text now try fonts that cover Japanese first, so digits and letters no longer shift there either.
- If you have chosen a body font in Settings, your choice still comes first.
- Because the font is bundled, the downloads are a little larger.

### 🐧 Linux

- **The `uvf` command now runs on older Linux systems.** In v2.0.0, `uvf` needed glibc 2.38 or later and did not start on Ubuntu 22.04 and similar. It now runs on glibc 2.34 or later (Ubuntu 22.04, Debian 12, RHEL 9 family or later).
- Starting UwView where there is no display (no DISPLAY) used to crash with error details. It now tells you to use `uvf` in such environments and exits.
- On systems without a `~/.config` folder, settings were read from and written to **the current folder**. They now go under your home folder (`~/.config`). If the home folder cannot be determined, UwView says so and exits.

### 🪟 Windows (ARM64)

- **The xz/lzma/zstd libraries (liblzma, libzstd) are now included.** Up to v2.0.0, the Windows (ARM64) build could open xz, lzma and zst files, but more slowly than the Windows (x64) build. It now uses the same libraries as the x64 build.

### 📄 License notices

- The copyright notices and full license texts of the open-source components are now included in the `third-party` folder of every download (see `third-party/THIRD-PARTY-NOTICES.txt` for the list).

### 📥 Install / download

```bash
brew install --cask amru195704/uwview/uwview     # Mac (update: brew upgrade --cask uwview)
scoop install uwview                             # Windows (update: scoop update uwview)
sudo snap install uwview                         # Linux (update: snap refresh uwview)
```

To install by hand, get the files from **Assets** below. The Mac builds are dmg files (`arm64` for Apple silicon, `x64` for Intel), Windows builds are zip files (`x64`, `arm64`) and Linux builds are tar.gz files (`x86_64`, `aarch64`). Checksums are in `SHA256SUMS-2.0.1.txt`.

```
ed572b17e33167286768b4ade915d4c5470abc74c61bae1ba824d49e6b2947f2  UwView-2.0.1-linux-aarch64.tar.gz
976a6bee13b25240cc35e1600041c5a608741d2e89fe23fe6fa4bbc37b0c4a9f  UwView-2.0.1-linux-x86_64.tar.gz
f6af775d4077c674ae93c40c6c038a195a7711bd79fe249599a87ed0ffd417be  UwView-2.0.1-mac-arm64.dmg
135dacc6a4f7b2ff667e0d80d1be92dfe9e60d5223768021746f66d43ef20b72  UwView-2.0.1-mac-x64.dmg
7f984f1f9d0885eb2e40bc9e7a1e2c1660370a3e1faffd430b59f240634d1a79  UwView-2.0.1-win-arm64.zip
ae0699243ec0342663b2414446808a3588dec1e7bc420e8a131d70f651ccab70  UwView-2.0.1-win-x64.zip
(Built 2026-12-06. The macOS builds are signed and notarized. All build numbers are 26.12.06.21, Japan time.)
```

> **GitHub Releases is the source of the downloads.** Homebrew, Scoop and Snap use the same files (Homebrew and Scoop verify SHA256).

---

**Supporting UwView**: The free edition stays free. If you would like it to keep going, you can support it via [GitHub Sponsors](https://github.com/sponsors/amru195704) (optional). Bug reports and measurements from your own huge files help too → [Issues](https://github.com/amru195704/UwView/issues). If you use it at work, buying [UwView Pro](https://uvp.y42u.net/en/pro-en/) supports it.
