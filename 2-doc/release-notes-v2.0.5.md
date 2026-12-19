*日本語 ｜ [English](#uwview-v205--fixed-star-english)*

## UwView v2.0.5 — Fixed Star

（前の版は v2.0.4 “Fixed Star” です → [v2.0.4](https://github.com/amru195704/UwView/releases/tag/v2.0.4)）

### 💾 保存

- **検索結果・キーの割り当て・強調の設定などを保存するとき、まず一時ファイルに書き、書き終えてから入れ替えるようにしました。** 途中で止まっても、元のファイルはそのまま残ります。
- 窓を閉じるときに保存の途中だったら、書き終えてから閉じます。
- 保存に失敗したとき（ディスクがいっぱい など）は、黙らずに理由を出します。

### ⌨️ コマンド（uvf）

- `uvf --help` の最後に、詳しい使い方のページ（uvf コマンド操作マニュアル）への案内を 1 行足しました。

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

チェックサムは `SHA256SUMS-2.0.5.txt` にあります。

```
cb8507cb15119b13e8762286c6805da0c97359f38bf4ae0610123cbaacb3e878  UwView-2.0.5-linux-aarch64.tar.gz
cf1b2edfbae12bb0b6790ca971261fd2760fd833c43e77d664d55ef225be687e  UwView-2.0.5-linux-x86_64.tar.gz
5d620561661dedc57c236b0438797d34a02b3b39a2d0091a19602176c87c42c9  UwView-2.0.5-mac-arm64.dmg
a68a45dac685c4df965320d72016bf2aeab652b2a32d4ccebf0343d28cef9393  UwView-2.0.5-mac-x64.dmg
3dc777f33e5499d7b6a3efb7045f6fa0fc329c9ed7ad294b3b982f4c0a7595da  UwView-2.0.5-win-arm64.zip
56d49d1256eab9ed4a02c1ba11a6cf57e40223da227b899c176f045bba5d9692  UwView-2.0.5-win-x64.zip
（2026-12-19 作成。macOS 版は署名・公証済み。ビルド番号はすべて 26.12.19.16（日本時間）です）
```

> **配布は GitHub Releases が元です。** Homebrew・Scoop・Snap も、ここのファイルを使います（Homebrew と Scoop は SHA256 を照合します）。操作説明とお知らせは blog サイト（https://uvp.y42u.net/）に載せています。

---

**支援について**: UwView は今後も無料です。続いてほしいと思っていただけたら [GitHub Sponsors](https://github.com/sponsors/amru195704) からどうぞ（任意です）。不具合の報告や、手元の巨大ファイルで測った結果も助かります → [Issues](https://github.com/amru195704/UwView/issues)。

---

## UwView v2.0.5 — Fixed Star (English)

*[日本語](#uwview-v205--fixed-star) ｜ English*

(The previous release is v2.0.4 "Fixed Star" → [v2.0.4](https://github.com/amru195704/UwView/releases/tag/v2.0.4))

### 💾 Saving

- **Search results, key bindings, highlight settings and other files are now written to a temporary file first, and swapped in only once the write has finished.** If saving stops partway, the original file is left as it was.
- If you close the window while a save is in progress, UwView finishes writing before it closes.
- When saving fails (for example because the disk is full), UwView now tells you why instead of failing silently.

### ⌨️ Command line (uvf)

- `uvf --help` now ends with a line pointing to the detailed guide (the uvf command manual).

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

Checksums are in `SHA256SUMS-2.0.5.txt`.

```
cb8507cb15119b13e8762286c6805da0c97359f38bf4ae0610123cbaacb3e878  UwView-2.0.5-linux-aarch64.tar.gz
cf1b2edfbae12bb0b6790ca971261fd2760fd833c43e77d664d55ef225be687e  UwView-2.0.5-linux-x86_64.tar.gz
5d620561661dedc57c236b0438797d34a02b3b39a2d0091a19602176c87c42c9  UwView-2.0.5-mac-arm64.dmg
a68a45dac685c4df965320d72016bf2aeab652b2a32d4ccebf0343d28cef9393  UwView-2.0.5-mac-x64.dmg
3dc777f33e5499d7b6a3efb7045f6fa0fc329c9ed7ad294b3b982f4c0a7595da  UwView-2.0.5-win-arm64.zip
56d49d1256eab9ed4a02c1ba11a6cf57e40223da227b899c176f045bba5d9692  UwView-2.0.5-win-x64.zip
(Built 2026-12-19. The macOS builds are signed and notarized. All build numbers are 26.12.19.16, Japan time.)
```

> **GitHub Releases is the source of the downloads.** Homebrew, Scoop and Snap use the same files (Homebrew and Scoop verify SHA256).

---

**Supporting UwView**: UwView stays free. If you would like it to keep going, you can support it via [GitHub Sponsors](https://github.com/sponsors/amru195704) (optional). Bug reports and measurements from your own huge files help too → [Issues](https://github.com/amru195704/UwView/issues).
