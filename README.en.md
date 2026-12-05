# Lanxia Archive

[简体中文](README.md) | English | [日本語](README.ja.md)

Lanxia Archive is a Windows archive utility designed for **legacy ZIPs whose filenames become garbled across languages and systems**. Check the filenames and preview the contents before choosing what to extract.

## Why I built it

I often ran into garbled Japanese filenames when opening archives for Japanese-language games. That made it hard to find the file I wanted. I built Lanxia Archive to make that part easier. I wanted to read Chinese and Japanese filenames, see what was inside, and extract just the files I needed. When creating a new archive, I also wanted those names to stay readable on a PC set to another language.

![Lanxia Archive application and archive file icons](docs/icon-preview.png)

## Key advantages

Older tools may write ZIP entry names in Shift-JIS, GBK, or Big5 without clearly identifying the encoding. An archive reader using a different code page can show unreadable names even when the files themselves are intact. For example, `日本語のファイル.txt` in an older Japanese software archive may look garbled on a Chinese Windows installation. [ZIP format specification](https://pkware.cachefly.net/webdocs/casestudies/APPNOTE.TXT)

- **Read the metadata, then infer the encoding.** Lanxia uses the ZIP UTF-8 flag and valid Unicode path fields when available. For unmarked entries, it considers multiple names in the same archive, which helps when any one name is too short to provide much evidence.
- **Review the result before extracting.** The window displays the detected encoding. Hover over it in the status bar to see the candidates. If the result looks wrong, choose another option under **Filename encoding** and check the updated list.
- **Preview files inside the archive.** Open image and text previews, then extract the full archive or only selected items. Automatic encoding inference focuses on ZIP. The underlying reader decodes names for some other formats.
- **Keep Chinese and Japanese filenames when repacking.** For unencrypted ZIPs, Lanxia writes filenames in UTF-8 and marks them as such so they are easier to read on PCs set to a different language.

## Installation and languages

Supports Windows 10 22H2 and Windows 11 (x64). GitHub has no published installer yet. Use an installer you already have, or build one from source below. [GitHub Releases](https://github.com/siyucong/Lanxia-Archive/releases)

| Installer | When to use it |
| --- | --- |
| Offline | Includes the .NET Desktop Runtime and installs without an internet connection |
| Slim | Installs and runs offline on a PC that already has the .NET 10 Desktop Runtime (x64) |

The app and installer support Simplified Chinese, English, and Japanese. The app starts in the Windows display language when that language is supported. Use the **Language** menu in the top right to change it. The app restarts and reopens the current archive. For the CLI, try `darc --lang en-US --help`. It also supports `zh-CN` and `ja-JP`.

Open **File associations** in the app or Start menu to select extensions in Windows Default apps. With File Explorer integration enabled, Shift-right-click a single file or folder for quick ZIP and 7z creation, encrypted archives, or a custom destination. To uninstall, go to **Settings → Apps → Installed apps**.

## Supported formats

| Read | Extensions |
| --- | --- |
| ZIP | `.zip`, `.zipx` |
| 7-Zip | `.7z` |
| RAR | `.rar` |
| TAR | `.tar` |
| gzip | `.gz`, `.tgz` |
| bzip2 | `.bz2`, `.tbz2` |
| XZ | `.xz`, `.txz` |
| Zstandard | `.zst` |
| LZH/LHA | `.lzh`, `.lha` |
| CAB | `.cab` |
| ISO | `.iso` |

Lanxia creates ZIP and 7z archives and can test archive integrity. The ZIP writer does not yet support ZIP64.

## Build from source

Requires Windows and the .NET 10 SDK.

```powershell
dotnet test -c Release
dotnet run --project src/DeepArc.App
dotnet run --project src/DeepArc.Cli -- --help
```

Use `tools/make-icon.ps1` to export icons with Python, Pillow, and PySide6. The installer script, `tools/build-installer.ps1`, takes paths to the Inno Setup 6 compiler, the Simplified Chinese language file, and the 7-Zip 26.03 license. Installers are written to `releases/`. The script builds the offline installer by default. Pass `-Slim` to build the slim edition.

## Author and licenses

Developed by **siyucong**. The project source is licensed under [Apache License 2.0](LICENSE). See [NOTICE](NOTICE) for attribution and [BRANDING.md](BRANDING.md) for the developer mark.

The project uses SharpCompress, SharpSevenZip, and 7-Zip under their own licenses. The installer includes license texts and upstream source links in `licenses/`.
