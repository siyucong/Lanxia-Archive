# DeepArc

DeepArc 是一款 Windows 压缩工具，重点处理旧 ZIP 的中日文文件名。可以打开压缩包、预览其中的图片和文本、检查完整性，并创建 ZIP 或 7z。

![DeepArc 图标预览](docs/icon-preview.png)

## 安装

从 [GitHub Releases](https://github.com/siyucong/DeepArc/releases) 下载 `DeepArc-Setup-1.0.0-win-x64.exe`。安装程序面向 Windows 10 22H2 和 Windows 11 的 x64 环境，包含 .NET 10 桌面运行时。可以从 Windows「设置 → 应用 → 已安装的应用」卸载。

安装后，在 DeepArc 窗口中点「文件关联」，或从开始菜单打开「DeepArc - 文件关联」，然后在 Windows 默认应用中选择扩展名。启用资源管理器集成后，按住 Shift 右键单个文件或文件夹，可选一键打包为 ZIP、7z、加密打包或压缩添加到指定位置。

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

## 开发者标识与依赖

DeepArc 由 **siyucong** 开发。源码采用 [Apache License 2.0](LICENSE)，作者署名见 [NOTICE](NOTICE)。

个人开发标识以 SVG 保存，蓝色拉链压缩包图标和安装界面都使用了它。标识单独保留权利，见 [BRANDING.md](BRANDING.md)。

DeepArc 使用 SharpCompress、SharpSevenZip 和 7-Zip。它们各自适用原有许可证，安装包的 `licenses/` 目录包含许可文件和上游源码地址。
