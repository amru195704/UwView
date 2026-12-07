*日本語 ｜ [English](#uwview-v202--fixed-star-english)*

## UwView v2.0.2 — Fixed Star

（前の版は v2.0.1 “Fixed Star” です → [v2.0.1](https://github.com/amru195704/UwView/releases/tag/v2.0.1)）

### 🐧 Linux

- **libicu（ICU のライブラリ）が入っていない Linux で UwView を起動すると、エラーの詳細を出して落ちていました。** 画面（DISPLAY）の無い所では `uvf` を使うよう案内して終わります。画面はあるが libicu が無い所では、libicu を入れるよう案内して終わります。
- 画面用のライブラリ（libfontconfig など）が入っていないサーバーでも、同じように案内を出して終わります（v2.0.1 まではエラーの詳細を出して落ちていました）。
- **画面の無い所で `uvf -open` を実行すると、何も開かないまま成功（終了コード 0）で終わっていました。** 案内を出して、失敗（終了コード 2）で終わります。
- libicu の無い Linux で、手がかりになる文字を含まない正規表現を大きなファイル（256MB 以上）に当てると、`uvf` が落ちていました。落ちずに探します。
- 英語の画面で、右下の処理時間の表示のかっこが別の記号に化けていました（`Last: Open 41 ms (3 lines)` と出ます）。コマンドラインの窓の区切りも、英語では半角にしました。

### 🍎 Mac

- **Finder の「このアプリケーションで開く」や `open -a UwView ファイル` で、ファイルが開かれず開始画面になっていました。** 渡したファイルを開きます（起動中の UwView に渡したときも開きます）。

### 🔤 画面の文字

- 設定で、日本語を持たない字体を本文のフォントに選んだとき、日本語のある行だけ文字が下がり、行番号と本文の高さがずれていました。どの行も同じ高さ・同じ基準線で描きます。

### 📥 インストール・ダウンロード

```bash
brew install --cask amru195704/uwview/uwview     # Mac（更新は brew upgrade --cask uwview）
scoop install uwview                             # Windows（更新は scoop update uwview）
sudo snap install uwview                         # Linux（更新は snap refresh uwview）
```

手で入れる場合は、このページの下の **Assets** から取ってください。Mac は dmg（Apple シリコン〈M1〜M4〉用の `arm64`・Intel 用の `x64`）、Windows は zip（`x64`・`arm64`）、Linux は tar.gz（`x86_64`・`aarch64`）です。チェックサムは `SHA256SUMS-2.0.2.txt` にあります。

```
d461cff6bb3b508493ac5889c592da42c0fc1e6be446b6affdbf1a7726cfd4e7  UwView-2.0.2-linux-aarch64.tar.gz
5f28ef3aca4a0c79c91711de9e13297af29672c2fee7f022040e08e6b705a89b  UwView-2.0.2-linux-x86_64.tar.gz
7946f9a598a60de284ee0a04494652f30c7b4f5f02a23212c80cea147008c884  UwView-2.0.2-mac-arm64.dmg
d96a254dcdfe8ce6b08a4f59e0869086da2e23ee8b6afd4a57612ffe2a369df8  UwView-2.0.2-mac-x64.dmg
fd3d4c6d49defb86ff617ac81febbb7c00f6a89fdfced974e61ae72de4a213fb  UwView-2.0.2-win-arm64.zip
349bdd7b1c7587cebfe18712b99aa1d8ad4a120a51cdd687109adb206a903f0a  UwView-2.0.2-win-x64.zip
（2026-12-07 作成。macOS 版は署名・公証済み。ビルド番号はすべて 26.12.07.18（日本時間）です）
```

> **配布は GitHub Releases が元です。** Homebrew・Scoop・Snap も、ここのファイルを使います（Homebrew と Scoop は SHA256 を照合します）。操作説明とお知らせは blog サイト（https://uvp.y42u.net/）に載せています。

---

**支援について**: UwView（無料版）は今後も無料です。続いてほしいと思っていただけたら [GitHub Sponsors](https://github.com/sponsors/amru195704) からどうぞ（任意です）。不具合の報告や、手元の巨大ファイルで測った結果も助かります → [Issues](https://github.com/amru195704/UwView/issues)。会社でお使いなら [UwView Pro](https://uvp.y42u.net/pro/) の購入が支援になります。

---

## UwView v2.0.2 — Fixed Star (English)

*[日本語](#uwview-v202--fixed-star) ｜ English*

(The previous release is v2.0.1 "Fixed Star" → [v2.0.1](https://github.com/amru195704/UwView/releases/tag/v2.0.1))

### 🐧 Linux

- **On Linux without libicu (the ICU library), starting UwView crashed with an error dump.** Where there is no screen (DISPLAY), it now tells you to use `uvf` and exits. Where there is a screen but no libicu, it tells you to install libicu and exits.
- On servers without the libraries the screen needs (libfontconfig and so on), it also prints a message and exits (through v2.0.1 it crashed with an error dump).
- **Running `uvf -open` where there is no screen ended with success (exit code 0) although nothing was opened.** It now prints a message and ends with failure (exit code 2).
- On Linux without libicu, `uvf` crashed when a regular expression with no literal text to look for was run on a large file (256 MB or more). It now searches without crashing.
- In the English screen, the parentheses in the timing shown at the bottom right were replaced by another symbol (it now shows `Last: Open 41 ms (3 lines)`). The separators in the Command Line window are also half-width in English.

### 🍎 Mac

- **"Open With" in Finder and `open -a UwView file` started the app but did not open the file.** The file you pass is now opened (also when UwView is already running).

### 🔤 Text display

- When a font without Japanese was chosen as the body font in Settings, lines containing Japanese were drawn slightly lower, so the line numbers and the text did not line up. Every line is now drawn at the same height and on the same baseline.

### 📥 Install / download

```bash
brew install --cask amru195704/uwview/uwview     # Mac (update: brew upgrade --cask uwview)
scoop install uwview                             # Windows (update: scoop update uwview)
sudo snap install uwview                         # Linux (update: snap refresh uwview)
```

To install by hand, get the files from **Assets** below. The Mac builds are dmg files (`arm64` for Apple silicon, `x64` for Intel), Windows builds are zip files (`x64`, `arm64`) and Linux builds are tar.gz files (`x86_64`, `aarch64`). Checksums are in `SHA256SUMS-2.0.2.txt`.

```
d461cff6bb3b508493ac5889c592da42c0fc1e6be446b6affdbf1a7726cfd4e7  UwView-2.0.2-linux-aarch64.tar.gz
5f28ef3aca4a0c79c91711de9e13297af29672c2fee7f022040e08e6b705a89b  UwView-2.0.2-linux-x86_64.tar.gz
7946f9a598a60de284ee0a04494652f30c7b4f5f02a23212c80cea147008c884  UwView-2.0.2-mac-arm64.dmg
d96a254dcdfe8ce6b08a4f59e0869086da2e23ee8b6afd4a57612ffe2a369df8  UwView-2.0.2-mac-x64.dmg
fd3d4c6d49defb86ff617ac81febbb7c00f6a89fdfced974e61ae72de4a213fb  UwView-2.0.2-win-arm64.zip
349bdd7b1c7587cebfe18712b99aa1d8ad4a120a51cdd687109adb206a903f0a  UwView-2.0.2-win-x64.zip
(Built 2026-12-07. The macOS builds are signed and notarized. All build numbers are 26.12.07.18, Japan time.)
```

> **GitHub Releases is the source of the downloads.** Homebrew, Scoop and Snap use the same files (Homebrew and Scoop verify SHA256).

---

**Supporting UwView**: The free edition stays free. If you would like it to keep going, you can support it via [GitHub Sponsors](https://github.com/sponsors/amru195704) (optional). Bug reports and measurements from your own huge files help too → [Issues](https://github.com/amru195704/UwView/issues). If you use it at work, buying [UwView Pro](https://uvp.y42u.net/en/pro-en/) supports it.
