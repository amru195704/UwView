# Windows ARM64 に同梱する展開ライブラリ

win-x64 と同じ役目（`../win-x64/README.md`）。Windows には OS の liblzma・libzstd が無いので、実行ファイルの隣に置く。
**ARM64 は公式の Windows 配布物が使えないので、公式のソースから自分でビルドした**（指示-20261129-01・2026-11-29）。

| DLL | 版 | 元のソース | ライセンス |
|---|---|---|---|
| `liblzma.dll` | XZ Utils 5.8.4 | https://github.com/tukaani-project/xz/releases/download/v5.8.4/xz-5.8.4.tar.gz（署名 `.sig` を Lasse Collin の鍵 3690 C240 CE51 B467 0D30 AD1C 38EE 757D 6918 4620 で確認） | 0BSD |
| `libzstd.dll` | zstd 1.5.7 | https://github.com/facebook/zstd/releases/download/v1.5.7/zstd-1.5.7.tar.gz（`.sha256` と一致） | BSD 3-Clause（GPLv2 との二重ライセンスの BSD を選ぶ） |

- 公式ビルドを使わない理由: xz の公式 Windows 版（xz-5.8.4-windows.zip）は i686・x86-64 だけで ARM64 が無い。
  zstd の公式 win-arm64 版（1.6.0）は VC++ の実行時ライブラリ（VCRUNTIME140.dll）を要り、入っていない Windows では読み込めない。
- 版は win-x64 と同じ（xz 5.8.4・zstd 1.5.7）。依存は KERNEL32 と UCRT（api-ms-win-crt-*。Windows 10 以降に標準）だけで、win-x64 の liblzma と同じ。
- 公開している関数: liblzma は win-x64 と同じ 114 個（並列展開の `lzma_stream_decoder_mt` を含む）。libzstd は win-x64 の 185 個をすべて含む（ほかに上級者向けの関数も出る）。
- 道具: llvm-mingw 20261117（https://github.com/mstorsjo/llvm-mingw ・UCRT 版・macOS universal）。
  MinGW-w64 の実行時部分と LLVM の compiler-rt を静的に入れているので、その文書を `third-party/` に置く
  （`liblzma-COPYING.MinGW-w64-runtime.txt`・`libzstd-COPYING.MinGW-w64-runtime.txt`〔同じ文〕・`LLVM-compiler-rt-LICENSE.txt`）。
- ビルドの手順（CMake・Mac の上で）:
  - ツールチェーンのファイル: `CMAKE_SYSTEM_NAME=Windows`・`CMAKE_SYSTEM_PROCESSOR=ARM64`・コンパイラ `aarch64-w64-mingw32-clang`
  - 共通: `-DCMAKE_BUILD_TYPE=Release -DCMAKE_SHARED_LINKER_FLAGS="-static -Wl,-s"`
  - xz: `-DBUILD_SHARED_LIBS=ON -DXZ_NLS=OFF -DXZ_TOOL_XZ=OFF -DXZ_TOOL_XZDEC=OFF -DXZ_TOOL_LZMADEC=OFF -DXZ_TOOL_LZMAINFO=OFF -DXZ_TOOL_SCRIPTS=OFF -DXZ_DOC=OFF`
  - zstd（`build/cmake`）: `-DZSTD_BUILD_SHARED=ON -DZSTD_BUILD_STATIC=OFF -DZSTD_BUILD_PROGRAMS=OFF -DZSTD_BUILD_TESTS=OFF -DZSTD_MULTITHREAD_SUPPORT=ON`
- SHA-256（2026-11-29 のビルド）:
  - liblzma.dll `c9d970bc93b39630ebf8449ef72ae4681d1e84c72f86a5d4758e5785d72857a9`
  - libzstd.dll `ccd760ae5079cebe3cc184fc251408198ca94cee973aea7bbc513c32655f3506`
- 実機（Windows ARM）: 2026-11-29 に W11 ARM の VM（CPU 2 つ）で、uvg が同梱の liblzma.dll を読み込んで使うことを確かめた（`uvg convert` で .xz〔展開して約 1 GB〕の展開が 4.2 秒・DLL なし〔UWVIEW_SYSTEM_DECODERS=0〕では 7.7 秒）。libzstd.dll（.zst）は実機では確かめていない。読み込めなければ uvf・uvg は .NET 向けの展開に戻る（遅いが動く）。
