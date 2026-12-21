# 待发布

- 修复连续打开多个网页时标签可能乱序的问题。延迟相同且相邻的网页会按列表顺序在新窗口中打开，支持 Chrome、Edge、Brave、Vivaldi 和 Chromium。其他浏览器或批量失败时逐项打开，标签顺序由浏览器决定。
- “添加网站”支持本地 HTML 地址（例如 file:///C:/pages/home.html），可和在线网页一起按顺序打开。

# QuickLauncher v1.0.2

本次为启动列表存储问题的专项修复版本。

## 一、主要功能修复

- **修复切换版本后项目列表为空**：安装版、便携版与本地构建版统一读取当前 Windows 用户的 `%LOCALAPPDATA%\QuickLauncher\items.xml`（通常位于 C 盘）。同一用户换用下载版、切换安装方式或重新解压程序后，继续使用已有项目、方案和设置。
- **保留正确的便携更新方式**：便携版仍下载便携 ZIP 并在原目录更新；统一数据位置不会将便携版转换成安装版。`portable.flag` 和 `--portable` 继续用于识别更新类型。

## 二、旧版数据兼容

- **首次迁移**：共享配置尚不存在时，便携版会自动校验并复制自身旧 `data\items.xml`，保留全部方案、当前方案、延迟、界面模式、语言和自动打开设置，旧文件及其备份保留在原位置。
- **已有列表优先**：共享配置已经存在时直接使用，不覆盖或自动合并旧便携列表；清空列表后也不会重新导入旧数据。迁移失败会提示原因并保留原文件，方便检查后重试。
- **备份与跨电脑使用**：所有版本的配置与备份统一保存在 `%LOCALAPPDATA%\QuickLauncher`，卸载安装版仍保留数据。复制便携程序文件夹到另一台电脑不会自动携带列表，迁移时请另外备份并复制配置文件。不同 Windows 用户的数据分别保存。

---

**下载**：安装版选择 `QuickLauncher-1.0.2-windows-setup.exe`；便携版选择 `QuickLauncher-1.0.2-windows-portable.zip`，解压后运行。

支持 Windows 10/11，需要 .NET Framework 4.7 或更高版本。安装版和便携版均保留个人列表与设置，发布包不包含个人启动数据。当前安装包未签名。

使用说明见 [README](https://github.com/WalterLyle/quick-launcher#readme) · [English](https://github.com/WalterLyle/quick-launcher/blob/main/README.en.md)。
