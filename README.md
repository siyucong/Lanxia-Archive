# 蓝匣压缩 · Lanxia Archive

简体中文 | [English](README.en.md) | [日本語](README.ja.md)

蓝匣压缩是一款 Windows 压缩工具，重点处理**旧 ZIP 在不同语言的电脑上打开时文件名乱码**的问题。打开压缩包后，可以先确认文件名和预览内容，再选择要解压的文件。

## 开发缘起

我自己玩日语游戏时，经常碰到压缩包一打开，里面的日文文件名就变成乱码。光看列表，很难找到自己要的文件。我做蓝匣压缩，就是想把这一步做顺一点。先让中日文文件名读得出来，能在包里看清内容，再选需要的文件解压。重新打包时，也希望这些名字换一台不同语言的电脑还能读得出来。

![蓝匣压缩的应用图标和压缩文件图标](docs/icon-preview.png)

## 主要优势

旧工具可能用 Shift-JIS、GBK 或 Big5 写入文件名，却没有在 ZIP 里留下明确的编码标记。读取工具如果按另一种代码页解码，文件内容完整也可能出现乱码。例如，日本版旧软件的 ZIP 在中文 Windows 上打开时，`日本語のファイル.txt` 可能显示成一串难以辨认的字符。 [ZIP 格式规范](https://pkware.cachefly.net/webdocs/casestudies/APPNOTE.TXT)

- **先读标记，再自动推断。** 用 ZIP 内的 UTF-8 标志和有效的 Unicode 路径字段识别文件名。对于缺少标记的条目，结合包内多个名称判断编码，适合单个文件名太短、难以判断的情况。
- **看见结果再决定。** 窗口会显示识别出的编码。将鼠标停在状态栏的编码上可查看候选，识别不确定时可在「文件名编码」里换一个编码，立即核对列表。
- **解压前先看内容。** 可以预览包里的图片和文本，再解压整个包或选中的条目。自动推断的重点是 ZIP，部分其他格式由底层读取库解码。
- **重新打包时保留中日文文件名。** 创建普通 ZIP 时用 UTF-8 写入并标记文件名，方便在不同语言的电脑上打开。

## 安装与语言

适用于 Windows 10 22H2 和 Windows 11（x64）。GitHub 暂无已发布的安装包；可用已有的本地安装包，或按下文从源码构建。 [GitHub Releases](https://github.com/siyucong/Lanxia-Archive/releases)

| 安装包 | 适用情况 |
| --- | --- |
| 离线版 | 自带 .NET 桌面运行时，可断网安装 |
| 轻量版 | 电脑已经安装 .NET 10 桌面运行时（x64）时，可断网安装和使用 |

界面和安装程序支持简体中文、English、日本語。软件默认采用 Windows 的受支持界面语言，可在右上角的「语言」菜单切换。切换后会重启并重新打开当前压缩包。命令行可用 `darc --lang zh-CN --help` 查看相应语言的帮助，也支持 `en-US` 和 `ja-JP`。

在窗口或开始菜单打开「文件关联」，可到 Windows 默认应用中选择关联格式。安装时启用资源管理器集成后，按住 Shift 右键单个文件或文件夹，可一键打包为 ZIP、7z、加密打包或指定保存位置。可在 Windows「设置 → 应用 → 已安装的应用」卸载。

## 支持格式

| 读取 | 扩展名 |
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

可创建 ZIP 和 7z，也可以检查压缩包完整性。用于创建 ZIP 的写入器暂不支持 ZIP64。

## 从源码构建

需要 Windows 和 .NET 10 SDK。

```powershell
dotnet test -c Release
dotnet run --project src/DeepArc.App
dotnet run --project src/DeepArc.Cli -- --help
```

用 `tools/make-icon.ps1` 导出图标，需要 Python、Pillow 和 PySide6。`tools/build-installer.ps1` 需要传入 Inno Setup 6 编译器、简体中文语言文件和 7-Zip 26.03 许可证的路径，构建产物位于 `releases/`。默认生成离线版，加 `-Slim` 生成轻量版。

## 作者与许可证

由 **siyucong** 开发。项目源码采用 [Apache License 2.0](LICENSE)，作者署名见 [NOTICE](NOTICE)，个人标识的使用说明见 [BRANDING.md](BRANDING.md)。

项目使用 SharpCompress、SharpSevenZip 和 7-Zip。第三方库各自适用原有许可证，安装包的 `licenses/` 目录包含许可文件和上游源码地址。
