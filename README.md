# 蓝匣压缩 · Lanxia Archive

蓝匣压缩 是一款 Windows 压缩工具，重点处理旧 ZIP 的中日文文件名。可以打开压缩包、预览其中的图片和文本、检查完整性，并创建 ZIP 或 7z。

![蓝匣压缩 图标预览](docs/icon-preview.png)

界面和安装程序支持简体中文、English、日本語。软件默认使用 Windows 的受支持界面语言，也可从窗口右上角的「语言」菜单切换。切换后会重启并重新打开当前压缩包。命令行可用 `darc --lang en-US --help` 指定提示语言，也支持 `zh-CN` 和 `ja-JP`。

## 安装

从 [GitHub Releases](https://github.com/siyucong/Lanxia-Archive/releases) 下载 `DeepArc-Setup-1.0.0-win-x64.exe`。安装程序面向 Windows 10 22H2 和 Windows 11 的 x64 环境，包含 .NET 10 桌面运行时。可以从 Windows「设置 → 应用 → 已安装的应用」卸载。

安装后，在 蓝匣压缩 窗口中点「文件关联」，或从开始菜单打开「蓝匣压缩 - 文件关联」，然后在 Windows 默认应用中选择扩展名。启用资源管理器集成后，按住 Shift 右键单个文件或文件夹，可选一键打包为 ZIP、7z、加密打包或压缩添加到指定位置。

## 格式

首版实测可打开 11 类格式、覆盖 16 个扩展名。

| 格式 | 扩展名 |
| --- | --- |
| ZIP | `.zip`、`.zipx` |
| 7-Zip | `.7z` |
| RAR | `.rar` |
| TAR | `.tar` |
| gzip | `.gz`、`.tgz` |
| bzip2 | `.bz2`、`.tbz2` |
| XZ | `.xz`、`.txz` |
| Zstandard | `.zst` |
| LZH/LHA | `.lzh`、`.lha` |
| CAB | `.cab` |
| ISO | `.iso` |

创建支持 ZIP 和 7z。ZIP 文件名支持 UTF-8、GB18030、Big5 和 Shift-JIS 等，自动检测后也可以手动切换。写入端暂不支持 ZIP64。

## 从源码构建

需要 Windows 和 .NET 10 SDK。

```powershell
dotnet test -c Release
dotnet run --project src/DeepArc.App
dotnet run --project src/DeepArc.Cli -- --help
```

使用 `tools/make-icon.ps1` 从 SVG 重新导出图标，需要 Python、Pillow 和 PySide6。安装包的构建脚本为 `tools/build-installer.ps1`，参数分别指向 Inno Setup 6 编译器、简体中文语言文件和 7-Zip 26.03 的许可证。编译好的安装包输出到 `releases/`。

默认构建离线安装包，内含 .NET 桌面运行时。加上 `-Slim` 可构建轻量安装包，适用于已安装 .NET 10 桌面运行时（x64）的 Windows。两种安装包提供相同的压缩功能、预览、右键菜单和文件关联入口。

## 开发者标识与依赖

蓝匣压缩 由 **siyucong** 开发。源码采用 [Apache License 2.0](LICENSE)，作者署名见 [NOTICE](NOTICE)。

个人开发标识以 SVG 保存，蓝色拉链压缩包图标和安装界面都使用了它。标识单独保留权利，见 [BRANDING.md](BRANDING.md)。

蓝匣压缩 使用 SharpCompress、SharpSevenZip 和 7-Zip。它们各自适用原有许可证，安装包的 `licenses/` 目录包含许可文件和上游源码地址。
