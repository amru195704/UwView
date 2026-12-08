*日本語 ｜ [English](#uwview-v202--fixed-star-english)*

## UwView v2.0.2 — Fixed Star

（前の版は v2.0.1 “Fixed Star” です → [v2.0.1](https://github.com/amru195704/UwView/releases/tag/v2.0.1)）

### 🐧 Linux

- **libicu（ICU のライブラリ）が入っていない Linux で UwView を起動すると、エラーの詳細を出して落ちていました。** 画面（DISPLAY）の無い所では `uvf` を使うよう案内して終わります。画面はあるが libicu が無い所では、libicu を入れるよう案内して終わります。
- libicu の無い Linux で出すこの案内は、設定で選んだ言語を見ず、`LANG` などで決まっていました。設定で言語を選んでいれば、その言語で出します。
- 画面用のライブラリ（libfontconfig など）が入っていないサーバーでも、同じように案内を出して終わります（v2.0.1 まではエラーの詳細を出して落ちていました）。
- **画面の無い所で `uvf -open` を実行すると、何も開かないまま成功（終了コード 0）で終わっていました。** 案内を出して、失敗（終了コード 2）で終わります。
- libicu の無い Linux で、手がかりになる文字を含まない正規表現を大きなファイル（256MB 以上）に当てると、`uvf` が落ちていました。落ちずに探します。
- 英語の画面で、右下の処理時間の表示のかっこが別の記号に化けていました（`Last: Open 41 ms (3 lines)` と出ます）。コマンドラインの窓の区切りも、英語では半角にしました。
- **日本語の字体が入っていない Linux で、日本語の画面のメニュー・ボタン・状態表示が全部「≣」になっていました。** 同梱の字体で日本語を描くようにしました（本文は v2.0.1 から同梱の字体で出ています）。
- **設定で言語を選んでいない PC で、画面は日本語なのに `uvf` の案内は英語になっていました。** `uvf` も OS の言語（Linux は `LC_ALL`・`LC_MESSAGES`・`LANG`）に合わせます。設定で言語を選んでいるときは、今までどおりその言語です。

### 🍎 Mac

- **Finder の「このアプリケーションで開く」や `open -a UwView ファイル` で、ファイルが開かれず開始画面になっていました。** 渡したファイルを開きます（起動中の UwView に渡したときも開きます）。
- **検索の完了の小窓（件数と時間）を出したままアプリを終了すると、エラーで落ちていました。** 落ちずに終わります。
- もう開いているファイルを Finder や `open -a` で渡すと、同じファイルのタブがもう 1 つ増えていました。タブを増やさず、開いているタブに移ります。
- Mac で、ファイルを付けて起動する（`uvf -open ファイル` や、本体にファイルを直接渡す）と、同じファイルのタブが 2 つ開いていました。1 つだけ開きます。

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
cd6541da9cb78163d143bff03176568030983f77768bd99738d85b066c213c2c  UwView-2.0.2-linux-aarch64.tar.gz
c27b2608e072e90ac36a853b9dda9d0d98e872afe91359457a288802935b507a  UwView-2.0.2-linux-x86_64.tar.gz
7a38b449f10ab652d552e49019caa3461a1b14a72e2895df850c3978ed5c4b79  UwView-2.0.2-mac-arm64.dmg
3fe0df7452bc5d0f6ebfa26a3a2a6ada8b2abad932cbed7961b1208fad86bb05  UwView-2.0.2-mac-x64.dmg
7c269db9243c6b89dd9b6dc227008bd32c7b732892548cbe2452d83717c23200  UwView-2.0.2-win-arm64.zip
f3ae4936ae7d97116795c7c9c771bfddb4d7054d0cd59de5b76479d51cf1505f  UwView-2.0.2-win-x64.zip
（2026-12-09 作成。macOS 版は署名・公証済み。ビルド番号はすべて 26.12.09.03（日本時間）です）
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
- That message on Linux without libicu ignored the language chosen in Settings and followed `LANG` and the like. If a language is chosen in Settings, the message now uses it.
- On servers without the libraries the screen needs (libfontconfig and so on), it also prints a message and exits (through v2.0.1 it crashed with an error dump).
- **Running `uvf -open` where there is no screen ended with success (exit code 0) although nothing was opened.** It now prints a message and ends with failure (exit code 2).
- On Linux without libicu, `uvf` crashed when a regular expression with no literal text to look for was run on a large file (256 MB or more). It now searches without crashing.
- In the English screen, the parentheses in the timing shown at the bottom right were replaced by another symbol (it now shows `Last: Open 41 ms (3 lines)`). The separators in the Command Line window are also half-width in English.
- **On Linux without any Japanese font, every menu, button and status text of the Japanese screen was drawn as "≣".** Japanese is now drawn with the bundled font (the body text has used it since v2.0.1).
- **On a PC where no language was chosen in Settings, the screen was in Japanese but the messages of `uvf` were in English.** `uvf` now follows the OS language as well (on Linux: `LC_ALL`, `LC_MESSAGES`, `LANG`). When a language is chosen in Settings, that language is used as before.

### 🍎 Mac

- **"Open With" in Finder and `open -a UwView file` started the app but did not open the file.** The file you pass is now opened (also when UwView is already running).
- **Quitting the app while the small "search finished" window (count and time) was still open crashed with an error.** It now quits normally.
- Passing a file that was already open from Finder or with `open -a` added a second tab for the same file. It now switches to the open tab instead.
- On Mac, starting UwView with a file (`uvf -open file`, or passing a file straight to the app) opened two tabs for the same file. It now opens one.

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
cd6541da9cb78163d143bff03176568030983f77768bd99738d85b066c213c2c  UwView-2.0.2-linux-aarch64.tar.gz
c27b2608e072e90ac36a853b9dda9d0d98e872afe91359457a288802935b507a  UwView-2.0.2-linux-x86_64.tar.gz
7a38b449f10ab652d552e49019caa3461a1b14a72e2895df850c3978ed5c4b79  UwView-2.0.2-mac-arm64.dmg
3fe0df7452bc5d0f6ebfa26a3a2a6ada8b2abad932cbed7961b1208fad86bb05  UwView-2.0.2-mac-x64.dmg
7c269db9243c6b89dd9b6dc227008bd32c7b732892548cbe2452d83717c23200  UwView-2.0.2-win-arm64.zip
f3ae4936ae7d97116795c7c9c771bfddb4d7054d0cd59de5b76479d51cf1505f  UwView-2.0.2-win-x64.zip
(Built 2026-12-09. The macOS builds are signed and notarized. All build numbers are 26.12.09.03, Japan time.)
```

> **GitHub Releases is the source of the downloads.** Homebrew, Scoop and Snap use the same files (Homebrew and Scoop verify SHA256).

---

**Supporting UwView**: The free edition stays free. If you would like it to keep going, you can support it via [GitHub Sponsors](https://github.com/sponsors/amru195704) (optional). Bug reports and measurements from your own huge files help too → [Issues](https://github.com/amru195704/UwView/issues). If you use it at work, buying [UwView Pro](https://uvp.y42u.net/en/pro-en/) supports it.
