# UwView

*[日本語](README.md) ｜ English*

> **Notice: some features will be removed from UwView and UwDiff in the next major version (3.0)** (December 17, 2026)
>
> | Feature being removed | Where to find it |
> |---|---|
> | Opening, searching and comparing compressed files (gz, bz2, xz, lzma, zst, lz4, br) | [UwVGrep](https://tech-en.y42u.net/uwvgrep/), [UwVCmp](https://tech-en.y42u.net/uwvcmp/) |
> | Opening, searching and comparing text in PDF, Word and Excel files | [UwVGrep](https://tech-en.y42u.net/uwvgrep/), [UwVCmp](https://tech-en.y42u.net/uwvcmp/) |
> | Applying differences in UwDiff (`uvd apply`, and applying accepted changes in the app) | [UwVCmp](https://tech-en.y42u.net/uwvcmp/) |
>
> - **When**: the release date of 3.0 is not set. Once it is, we will announce it here at least 30 days in advance.
> - **Why**: each format relies on third-party components and has to be checked on three operating systems. That has become a lot of work, so we are bringing it together in UwVGrep and UwVCmp. From 3.0, these features will require a license there (a 7-day trial is available). Those sales fund development, including UwView and UwDiff.
> - **What stays**: opening, searching and comparing large text files, multi-file search, folder comparison and key-based CSV/TSV comparison remain available at no charge.
> - **Current version (2.x)**: the releases stay on GitHub and keep all their current features. Future fixes will go into 3.0 and later.

**Search in the CLI, read in the GUI. A CLI/GUI tool for investigating huge logs and text files.**

**The CLI (`uvf`) searches as fast as ripgrep, and the GUI opens files as fast as klogg.** The difference is that the two **connect in a single pass**. Type `uvf file 'word' -open` and the GUI opens the moment the search ends, with the hits already listed. **The GUI does not search again.**

📥 **[Download](https://uvp.y42u.net/en/uw-downloads-en/#uwview)** (same files on [GitHub Releases](https://github.com/amru195704/UwView/releases/latest)) · 🌐 **[Official site](https://uvp.y42u.net/en/)** · 🧪 **[Try it in your browser](https://amru195704.github.io/UwView/)** · 👤 **[Author on GitHub](https://github.com/amru195704)**  
📖 **[uvf command manual](2-doc/uvf_コマンド操作マニュアル.md)** · 🖥 **[GUI manual](2-doc/UwView_操作マニュアル.md)** ([PDF](2-doc/UwView_操作マニュアル.pdf)) — both in Japanese · 🧾 **[v2.0.0 release notes](https://github.com/amru195704/UwView/releases/tag/v2.0.0)**  
▶ **[Watch on YouTube (English)](https://www.youtube.com/playlist?list=PLBJs4svTLd_w)** · [Japanese](https://www.youtube.com/playlist?list=PLVa-Z1XEnkKs) · [Channel @uwviewapp](https://www.youtube.com/@uwviewapp)

> **The latest release is v2.0.x "Fixed Star".** It fixes how UTF-32 and UTF-16 files are told apart, among other fixes, and adds a support message bar at the bottom of the window (not modal; you can turn it off in Settings) ([release notes](https://github.com/amru195704/UwView/releases/tag/v2.0.0)).
> Since v1.9.0, the free edition can **search the text inside Word, Excel and PDF files**, and adds a dark theme, fonts, key bindings (vi/less preset), bookmarks in the result list and brace patterns `{a,b}` ([release notes](https://github.com/amru195704/UwView/releases/tag/v1.9.0)).
> The previous release, v1.8.1.9 "Finder Scope", added the Command Line: search from the window with the same arguments as `uvf`.
> Search many files with a single wildcard. Mix plain text with **seven compressed formats** (gz, bz2, xz, lzma, zst, lz4, br) in one run — no external commands needed.
> In v1.7.3.6.9 the second search of a cached file is at or above ripgrep, confirmed on macOS, Windows and Linux ([results on three systems](#results-on-three-operating-systems)).

---

## UwView in numbers

| When you want to… | The others | **UwView** |
|---|---|---|
| **Search a compressed log** (7 formats, 979 MB) | **On par** with ugrep and ripgrep; **up to 2.73× faster** than the standard grep tools (zgrep etc.) | **`uvf` comes out ahead in all 7 formats** |
| **Search 12 gz/plain files, ~60 GB uncompressed** | zgrep 89.35 s | **`uvf` 17.60 s (5.08× faster than zgrep)** |
| **Search 50 GB and read the hits in the GUI** | klogg (open + search) 108.1 s | **`uvf … -open` 50.76 s (2.13× faster than klogg)** |
| **Search 258 GB / 4.5 billion lines and hand the hits to the GUI** | klogg needs 258 s just to finish opening | **`uvf … -open` 261.37 s**, search done and hit list shown |

**Every figure in this table is the free edition (`uvf` and the GUI).** There is also a paid edition, [UwVGrep](https://tech.y42u.net/uwvgrep-en/) (formerly UwView Pro; 7-day free trial).

**Where we lose, first.**

- **On many small files, ripgrep is slightly faster** (Linux kernel source, 86,000 files, five searches combined: `uvf` at 1/1.20 of ripgrep — under 1.5×, so on par).
- **On Windows, ripgrep was faster for some compressed formats** (xz, zst and lz4 at 1/1.5–1/2.1; on par or better on macOS and Linux). We are still looking into why.

> A difference under 1.5× is written as "on par", never as a win. Timings are from one Mac (conditions at the [end of this page](#where-the-numbers-come-from)). **Do not compare seconds across machines.**

---

## CLI: against ripgrep and the grep family

### Search compressed logs as they are (7 formats)

The same 979 MB text, compressed in seven formats, searched for 東京 (hot, seconds). **Every tool's output matched `uvf` in line count and content.**

| Format | Standard grep (s) | ugrep 7.8.5 (s) | ripgrep 15.2.0 (s) | **`uvf`** (s) |
|---|---:|---:|---:|---:|
| gz | 0.90 (zgrep) | 0.45 | 0.43 | **0.33** |
| bz2 | 8.03 (bzgrep) | 7.62 | 7.89 | **7.43** |
| xz | 4.01 (xzgrep) | 3.64 | 4.21 | **3.37** |
| lzma | 3.21 (xzgrep) | 2.83 | 3.40 | **2.57** |
| zst | 0.63 (zstdgrep) | 0.65 | 0.54 | **0.50** |
| lz4 | 0.65 (lz4 -dc \| grep) | 0.33 | 0.31 | **0.28** |
| br | 1.33 (brotli -dc \| grep) | 0.91 | 0.87 | **0.74** |

- **For a one-off search, `uvf` comes out ahead in all seven formats.** Against ugrep and ripgrep, though, the gap is 1.03–1.36× — **on par**.
- **Against the standard grep tools there is a real gap**: **2.73×** on gz, **2.32×** on lz4, **1.80×** on br (bz2, xz, lzma and zst are on par).
- `uvf` **calls no external commands**. `rg -z` calls gzip, xz and so on for each format and silently skips the file when the command is missing.
- ag (The Silver Searcher) could not decompress four of the formats and crashed on files over 2 GB uncompressed, so it was left out of the comparison.

### Search many files at once

| hot | zgrep (s) | ugrep (s) | ripgrep (s) | **`uvf`** (s) |
|---|---:|---:|---:|---:|
| 5 gz files (~7.4 GB uncompressed) | 9.43 | 2.56 | 1.34 | **1.04** |
| 7 gz + 5 plain = 12 files (~60 GB uncompressed) | 89.35 | 25.38 | 24.62 | **17.60** |

- With 12 files, `uvf` is **5.08× zgrep** and on par with ugrep and ripgrep (1.44×, 1.40×). Cold (cache dropped), `uvf` 21.35 s and ugrep 26.85 s were on par too.

```bash
uvf '*.log' ERROR                    # every .log in this folder
uvf '**/*.log' ERROR -open           # include subfolders and send the hits to the GUI
uvf 'app.log,app.log.*.gz' ERROR     # plain and compressed together, in one run
```

Files are skipped by **the same rules as ripgrep** (`.ignore`, `.gitignore`, hidden files; use `--no-ignore` to keep them).

### One large file

Plain search for 東京 (seconds; cold = right after dropping the cache / hot = the second run straight after)

| 1st (cold) / 2nd (hot) | ripgrep 15.2.0 (s) | **`uvf`** (free, s) |
|---|---:|---:|
| 3 GB | 3.26 / 0.31 | **3.04 / 0.29** |
| 10 GB | 10.94 / 0.97 | **10.15 / 0.88** |
| 50 GB | 64.68 / 70.33 | **50.66 / 55.94** |

**`uvf` is on par with ripgrep or better at every size, on both the first and the second run** (v1.7.3.6.9 made counting newlines for line numbers 5× faster, which put the second run ahead of ripgrep too). At 50 GB the file does not fit in memory, so neither ripgrep nor `uvf` gets faster the second time (ripgrep's second run varies between 55 and 70 s from one measurement to the next).

Seven searches (plain, `-i`, `-E`, `-E` anchored, `-E -i`, `-v`, `-E -v`), cold + hot total:

| | ripgrep (s) | **`uvf`** (s) |
|---|---:|---:|
| 3 GB | 33.63 | 33.55 (on par, 1.00×) |
| 10 GB | 95.41 | 81.99 (on par, 1.16× faster than ripgrep) |
| 50 GB | 870.64 | 768.93 (on par, 1.13× faster than ripgrep) |

**Zero mismatched results.**

### Many small files

The Linux kernel source (86,602 files, about 22 KB on average) searched with `uvf 'src/linux/**' word -H`. Five searches (0 to 38,253 matching lines), totals in seconds:

| | First (cold, s) | Second (hot, s) | Total (s) |
|---|---:|---:|---:|
| ripgrep 15.2.0 | 22.76 | 7.47 | 30.22 |
| **`uvf`** (free) | 26.49 | 9.72 | 36.21 (ripgrep 1.20× faster, on par) |

This is where **ripgrep is slightly faster** (under 1.5×, so on par). In v1.7.3.6.5 the second run took about 18× as long as ripgrep, and in v1.7.3.6.8 still about 2.2×.

### Results on three operating systems

**v1.9.0 "Full Spectrum" (14 October 2026)**

The latest results, measured with v1.9.0 on a Mac (14 October 2026; Apple M4, 32 GB, external USB SSD). Ratios are ripgrep's time ÷ `uvf`'s time (total of cold + hot); under 1.5× counts as on par.

The same test suite was also run on Windows and Linux to confirm that **everything works correctly** (correctness tests: 66 input-type checks, 34–36 multi-file checks and 43 exclusion checks all passed, and the speed runs had zero mismatches against ripgrep). Windows and Linux speeds are shown in the two right-hand columns **for reference only**, since the machines and conditions differ from the Mac.

| ripgrep ÷ uvf (total of cold + hot) | **Mac** | Windows (reference) | Linux (reference) |
|---|---:|---:|---:|
| Free `uvf`, seven searches (3 GB / 10 GB) | **1.08 / 1.08** (on par) | 1.46 / 1.92 | 1.32 / 1.06 |
| Output check | **0 mismatches** | 0 mismatches | 0 mismatches |


Details: [the v1.9.0 "Full Spectrum" article](https://uvp.y42u.net/en/blog/uwview-v190-full-spectrum-en/).

**Previous run (v1.7.3.6.8–9, 4 October 2026)**


The same suite was run on macOS, Windows and Linux. **All correctness tests (66 input types, 36 multi-file, 43 exclusion) passed on all three, and the speed runs had zero mismatched results.** Figures are ratios to ripgrep (above 1 = `uvf` faster); **seconds are never compared across systems**.

| How many times faster than ripgrep | macOS (×) | Windows (×) | Linux (×) |
|---|---|---|---|
| Machine | Apple M4, 10 cores, 32 GB | x64, 8 logical cores, 16 GB | aarch64, **2 logical cores**, 7 GB |
| `uvf`, one large file, seven searches (3 GB / 10 GB / 50 GB) | 1.00 / 1.16 / 1.13 | 1.48 / 1.90 / **2.47** | 1.31 / 1.13 / 1.33 |
| `uvf`, many files (5 plain / 7 gz / 12 mixed) | 1.02 / 1.31 / 1.29 | 1.86 / 1.54 / 1.58 | 2.22 / 1.67 / 1.67 |

- **The gap is larger on Windows and Linux than on the Mac.** On Windows ripgrep's first run is slow; on Linux (2 cores) `rg -z` pays for calling external decompressors.
- **Weak spots**: on Windows, `uvf` is 1.5–2.1× slower than ripgrep on compressed xz, zst and lz4.
- Windows and Linux were measured with 1.7.3.6.8 (1.7.3.6.9 only changes searching many small files).

> **If you use `rg` on Windows:** on a 50 GB file, `--no-mmap` makes it **2.89×** faster → **[Article](https://uvp.y42u.net/en/blog/uvp-rg-no-mmap-50gb-en/)**

---

## GUI: against klogg

| cold | 3 GB (s) | 10 GB (s) | 50 GB (s) |
|---|---:|---:|---:|
| **Open**: klogg 24.11.0 | 3.65 | 10.98 | 52.55 |
| **Open**: **UwView GUI** | **2.99** | **10.13** | **50.44** |
| **Search**: klogg | 0.56 | 11.75 | 55.59 |
| **Search**: **UwView GUI** | **0.32** (1.75× faster than klogg) | **10.15** | **53.50** |
| **Find and read**: klogg (open + search) | 4.21 | 22.73 | 108.1 |
| **Find and read**: **`uvf … -open`** | **3.40** | **10.42 (2.18× faster than klogg)** | **50.76 (2.13× faster than klogg)** |

**Opening and searching are on par with klogg** (only the 3 GB search is 1.75×). **The gap opens up at "find it and read it."** klogg reads the file once to open it and again to search it. **`uvf … -open` reads it once, searching as it goes.**

**The GUI "just opening" versus `uvf … -open` "searching and handing the hits to the GUI": +0.41 / +0.29 / +0.32 s.** The file grows 17×, and the cost of searching stays at 0.3–0.4 s. From the end of the command to the hit list appearing in the GUI takes **0.03–0.08 s**, because the GUI only lays out the positions it was given.

### Even at 258 GB, the end of the file is there the moment it opens

klogg **cannot scroll to the end until its index is built** — **4 min 18 s** at 258 GB, and until then you only see the start. UwView **makes the whole file navigable first** and builds the index in the background.

| 258.68 GB, 4.5 billion lines | Until you can reach the end | What the GUI shows |
|---|---|---|
| klogg 24.11.0 | **4 min 18 s** | only the start, until the index is built |
| **UwView (free)** | **no wait** | the text (line numbers once the index is built; finishes opening in 4 min 15.5 s) |

Mouse wheel, dragging the scroll bar or `Cmd/Ctrl+End` — all reach the end straight after opening. Jumping to a line number feels instant whatever the file size (0.003 ms at 890 million lines).

---

## The paid edition (UwVGrep)

If you keep coming back to the same files or logs, there is a paid edition, **[UwVGrep](https://tech.y42u.net/uwvgrep-en/)** (the new name of UwView Pro; the command is `uvg`) with a 7-day free trial. It builds an index (`.uwvz`) so you can search and count the same files again and again at once, and you can use it from a window, the command line or your AI (MCP). Keys bought for UwView Pro work in UwVGrep as they are. See the product page for its features and prices.

To compare two files there is [UwVCmp](https://tech.y42u.net/uwvcmp-en/), and for Japanese coordinate conversion [UwGCnv](https://tech.y42u.net/uwgcnv/) (Japanese page; [the Uw series](https://tech.y42u.net/)).

---

## Install

**Mac (Homebrew)**
```bash
brew install --cask amru195704/uwview/uwview
```
**Windows (Scoop)**
```powershell
scoop bucket add uwview https://github.com/amru195704/scoop-uwview
scoop install uwview
```
**Linux (Snap)**
```bash
sudo snap install uwview
sudo snap alias uwview.uvf uvf                 # type uvf instead of uwview.uvf (once)
sudo snap connect uwview:removable-media       # to read USB and other removable media (/media, /mnt)
```
The snap can read files under your home folder and, after the connect command, removable media. Copy files such as `/var/log` under your home folder first.
**To install by hand**: download the dmg / zip / tar.gz from [GitHub Releases](https://github.com/amru195704/UwView/releases/latest).

Both Homebrew and Scoop fetch from the official GitHub Releases and check the SHA256. **The `uvf` command works straight away.** The Snap carries the official Linux build unmodified.
To update: `brew upgrade --cask uwview` / `scoop update uwview` / `sudo snap refresh uwview`.

---

## Usage

```bash
uvf japan-latest.osm '東京' -open    # search, then read the hits in the GUI
uvf app.log.zst ERROR                # compressed files are searched as they decompress (7 formats)
uvf '**/*.log' ERROR --files         # list the files that would be searched, without searching
```

**The GUI opens the moment the search ends, with a hit list carrying line numbers.** From there you read the lines around a hit, jump from the list, colour several keywords, search again with other conditions — that back-and-forth is what investigating is. Results from several files can also be opened in extra tabs (up to 8) from the file list.

Syntax, options, regular expressions, exit codes and a ripgrep cheat sheet are in the **[uvf command manual](2-doc/uvf_コマンド操作マニュアル.md)**;
the GUI (search, hit list, file list and tabs, highlighter, keys) is covered in the **[GUI manual](2-doc/UwView_操作マニュアル.md)** ([PDF](2-doc/UwView_操作マニュアル.pdf)). Both are in Japanese.

---

## Which one to use

| You want to… | Use |
|---|---|
| **Search in the CLI only** | **`uvf`** (free) — on par with ripgrep |
| **Search many files, compressed logs and files in different encodings together** | **`uvf '*.log' word`** (free; 7 compressed formats plus docx, xlsx and pdf; UTF-8, Shift-JIS, EUC-JP and UTF-16 are detected automatically) |
| **Search zip and pbf (OSM)** | the paid **[UwVGrep](https://tech.y42u.net/uwvgrep-en/)** |
| **Search in the CLI and read the hits in the GUI** | **`uvf … -open`** (free) — **the shortest path** |
| **Open a file in the GUI and look around** | **UwView GUI** (free) — scroll to the end the moment it opens |
| **Keep coming back to the same file or logs** | the paid **[UwVGrep](https://tech.y42u.net/uwvgrep-en/)** |
| **Edit** a huge file | **UwVGrep + Edit Upgrade** |
| Up to ~3 GB, no install | **[Browser edition](https://amru195704.github.io/UwView/)** |

**Both `uvf` and the GUI are in the free edition.** A single executable, no installer, the same on Windows / macOS / Linux.

---

## Features

**CLI (`uvf`)**: `-i`, `-E`, `-v`, exit codes 0/1/2 (hit / no hit / error, as grep), `-open`, `--json`, `--files`, `--tune` /
**search many files at once** (wildcards, `**`, comma lists; `.ignore` / `.gitignore` follow ripgrep's rules) /
**search 7 compressed formats as they are** (gz, bz2, xz, lzma, zst, lz4, br; no external commands; mix with plain text in one run)

**GUI**: **measured up to 258.68 GB / 4.5 billion lines** (with the free edition) / scroll to the end the moment it opens / hit list (original line numbers, jump, context, save) /
read results from many files (file list, up to 8 tabs) / colour several keywords (32 colours, 7 presets, `.uwvhl`) / minimap /
encoding detection (UTF-8, Shift-JIS, EUC-JP, UTF-16) / live tail / tabs, bookmarks, horizontal scroll, session restore / identical rendering on every OS

**Runs on**: .NET 10 / Avalonia UI 12.x / Windows, macOS, Linux. Linux needs glibc 2.34 or later (Ubuntu 22.04, Debian 12, RHEL 9 family or later). The `uvf` command in v2.0.0 needed glibc 2.38 or later; this is fixed in v2.0.1.

**Known limitation**: if a compressed file contains **a single line longer than 64 MiB** and that line matches, the search may stop (the file is not damaged). We favour speed, so no fix is planned; decompress such files before opening them.

---

## More detail

| | |
|---|---|
| 📖 **uvf command manual** (Japanese) | [2-doc/uvf_コマンド操作マニュアル.md](2-doc/uvf_コマンド操作マニュアル.md) — syntax, options, compressed files, regular expressions, exit codes, ripgrep cheat sheet, performance |
| 🖥 **GUI manual** (Japanese) | [2-doc/UwView_操作マニュアル.md](2-doc/UwView_操作マニュアル.md) · [PDF](2-doc/UwView_操作マニュアル.pdf) — layout, search, hit list, file list and tabs, highlighter, keys |
| 🧾 **Release notes** | [v2.0.4](https://github.com/amru195704/UwView/releases/tag/v2.0.4) (previous: [v2.0.3](https://github.com/amru195704/UwView/releases/tag/v2.0.3), [v2.0.2](https://github.com/amru195704/UwView/releases/tag/v2.0.2), [v2.0.1](https://github.com/amru195704/UwView/releases/tag/v2.0.1), [v2.0.0](https://github.com/amru195704/UwView/releases/tag/v2.0.0), [v1.9.1](https://github.com/amru195704/UwView/releases/tag/v1.9.1), [v1.9.0](https://github.com/amru195704/UwView/releases/tag/v1.9.0), [v1.8.1.9](https://github.com/amru195704/UwView/releases/tag/v1.8.1.9), [v1.7.3.7](https://github.com/amru195704/UwView/releases/tag/v1.7.3.7), [v1.7.3.6.9](https://github.com/amru195704/UwView/releases/tag/v1.7.3.6.9), [v1.7.3.6.7](https://github.com/amru195704/UwView/releases/tag/v1.7.3.6.7), [v1.7.3.6](https://github.com/amru195704/UwView/releases/tag/v1.7.3.6)) |
| ▶ **Videos (YouTube)** | [Playlist "UwView\|English"](https://www.youtube.com/playlist?list=PLBJs4svTLd_w) · [Japanese](https://www.youtube.com/playlist?list=PLVa-Z1XEnkKs) · [Channel @uwviewapp](https://www.youtube.com/@uwviewapp) — how to use v1.7.3.6 in 8 topics, plus an overview video |
| 📊 **All measurements and conditions** | [Benchmarks](https://uvp.y42u.net/en/benchmarks-en/) (EmEditor, klogg, 010 Editor, UltraEdit, Log Viewer, grep, ripgrep, amber, from 3 GB to 250 GB. **The numbers where we lose are published as they are.**) |
| 📖 **An honest re-measurement against klogg** | [Article](https://uvp.y42u.net/en/blog/uvp-klogg-open-lose-flow-win-en/) |
| 📖 **One 50 GB file, three arenas** | [Article](https://uvp.y42u.net/en/blog/uvp-three-arenas-50gb-en/) |
| 📖 **Choosing a log compression format (7 formats measured)** | [Article](https://uvp.y42u.net/en/blog/log-compression-format-choice-en/) |
| 📖 **ripgrep's `--no-mmap`** | [Article](https://uvp.y42u.net/en/blog/uvp-rg-no-mmap-50gb-en/) |
| 📰 **Press kit** | [PRESSKIT.md](press-kit/PRESSKIT.md) |

---

## Where the numbers come from

- **Machine**: MacBook Air (Apple M4, 10 cores, 32 GB memory), external USB SSD. Data: OpenStreetMap (Japan) XML; search word 東京. **Timings vary by machine. Do not compare seconds across machines.**
- **CLI, one large file and many small files**: `uvf` 1.7.3.6.9, ripgrep 15.2.0, 2026-10-04. Cold = right after dropping the cache (`sudo purge` + 10 s wait); hot = the second run straight after.
- **Three systems**: the Mac as above. Windows (x64, 8 logical cores, 15.6 GB) and Linux (aarch64, 2 logical cores, 7.0 GB): `uvf` 1.7.3.6.8, ripgrep 15.2.0 (15.1.0 on Linux), 2026-10-03. On Windows `uvf` was set to 4 threads.
- **CLI, 7 compressed formats and many files**: `uvf` 1.7.3.4 (search code identical to v1.7.3.6), ugrep 7.8.5, ripgrep 15.2.0, macOS's standard zgrep / bzgrep / xzgrep / zstdgrep, 2026-09-28. **Hot** (faster of two runs each); only the 12-file cold figures were measured separately. Every run's output was checked for line count and content. The 5-plain-file comparison alone is `uvf` 1.7.2.7 (cold + hot).
- **GUI vs klogg**: the latest comparison is v1.6.6, klogg 24.11.0, 2026-09-20, cold. 258 GB: v1.6.6, 2026-09-21.
- A difference under 1.5× is written as "on par".

---

## Supporting the project

**The free edition will stay free** — for personal use and for internal use inside a company.
Features of UwView may be added, changed or removed without prior notice.

If it earns its place in your work, you can support it through [GitHub Sponsors](https://github.com/sponsors/amru195704). **Entirely optional.**
**What helps more than money**: telling us when it did not work (which file, what went wrong), and **numbers from your
own huge files** — **measurements where we lose are especially welcome** → [Issues](https://github.com/amru195704/UwView/issues)

Development is funded mainly by sales of the paid editions ([UwVGrep](https://tech.y42u.net/uwvgrep-en/), [UwVCmp](https://tech.y42u.net/uwvcmp-en/), [UwGCnv](https://tech.y42u.net/uwgcnv/), Japanese page). **Buying one is the most direct support there is.**

## License

[PolyForm Internal Use License 1.0.0](LICENSE). **Free for personal use and internal business use.**
**Redistribution, bundling into a product or service, resale and supply to third parties are not permitted** — those
require a separate commercial (redistribution) license → [Issues](https://github.com/amru195704/UwView/issues).
**Packaging the unmodified official binaries is allowed, though** — see below.
Japanese reference translation: [LICENSEjp.txt](LICENSEjp.txt) (the English text is binding).

Copyright notices and full license texts of the bundled open-source components (.NET, Avalonia, SkiaSharp and others) are in the `third-party/` folder of every package (list: [`THIRD-PARTY-NOTICES.txt`](third-party/THIRD-PARTY-NOTICES.txt); on macOS: `UwView.app/Contents/Resources/third-party/`).

> **On packaging and package-manager submissions**
> **A Homebrew, Scoop or winget manifest that points at the official download
> ([GitHub Releases](https://github.com/amru195704/UwView/releases/latest)) is not redistribution** — the user's own
> machine fetches the file from the official source. **Submissions and pull requests of that kind are welcome.**
> For the hash in the manifest, use the `SHA256SUMS` attached to each release.
> **Packages that carry an unmodified copy of the official binaries (Flathub, Snap, AUR, distribution repositories and so on) are welcome too.**
> The conditions are in the "Additional Permission" section of [LICENSE](LICENSE): use the official release files without modifying the program
> (unpacking, placing them in the package layout and adding desktop entries or icons is fine), make sure the hashes match the release's `SHA256SUMS`,
> include or link the LICENSE and state that the software is not open source, do not suggest the package is made or endorsed by the author,
> and charge no fee for the software itself.
> Building from source, modified binaries and bundling into another product are not covered — please get in touch for those.

## Other products by the same author

The author on GitHub: **[amru195704](https://github.com/amru195704)** (including the comparison tool [UwDiff](https://github.com/amru195704/UwDiff))

iOS apps for surveyors and land investigators by the same author (y4u), independent of UwView:
**[GeoConverter Pro](https://gcpro.y42u.net/)** (coordinate conversion) · **[GeoPrism JP](https://gmp.y42u.net/)** (visualising datum shifts) · **[GeoDiveExa](https://y42u.net/tec001/)** (RTK-GNSS surveying)
