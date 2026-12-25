<h1 align="center">
  <br>
  <img width="128" height="128" alt="Xel Launcher logo" src="https://github.com/user-attachments/assets/448a8cf3-a270-4d82-810b-04119914a32a">
  <br>
  Xel Launcher
  <br>
</h1>

<h4 align="center">
  基于 <a href="https://github.com/AntdUI/AntdUI">AntdUI</a> 构建的游戏启动器，支持明日方舟、终末地多服切换与账号管理。
</h4>

<p align="center">
  <a href="./README.en.md">English</a>
  <span> | </span>
  <a href="./README.md">中文</a>
</p>

<p align="center">
  <img src="https://img.shields.io/badge/C%23-13-square" alt="C#">
  <img src="https://img.shields.io/badge/platform-Windows-blue" alt="Platform">
  <a href="http://www.apache.org/licenses/LICENSE-2.0"><img src="https://img.shields.io/badge/license-Apache%202.0-4EB1BA.svg?style=flat-square" alt="License"></a>
  <a href="https://www.nuget.org/packages/AntdUI"><img src="https://img.shields.io/nuget/v/AntdUI.svg?style=flat-square&label=AntdUI&logo=nuget" alt="AntdUI NuGet"></a>
  <br>
  <img src="https://img.shields.io/github/stars/lTinchl/Xel-Launcher" alt="Stars">
  <img src="https://img.shields.io/github/downloads/lTinchl/Xel-Launcher/total" alt="Downloads">
</p>

<p align="center">
  <a href="#已支持功能">功能</a>
  <span> | </span>
  <a href="./docs/wiki.zh-CN.md">文档</a>
  <span> | </span>
  <a href="#项目结构">项目结构</a>
  <span> | </span>
  <a href="#从源码构建">从源码构建</a>
  <span> | </span>
  <a href="#特别鸣谢">特别鸣谢</a>
</p>

## 已支持功能

- [x] 游戏服务器切换

	| 游戏 | 官服 | Bilibili | 日服 | 韩服 | 国际服 | Google Play | Steam |
	|------|:----:|:--------:|:----:|:----:|:------:|:-----------:|:-----:|
	| 明日方舟 | ✅ | ✅ | — | — | — | — | — |
	| 明日方舟:终末地 |   ✅ | ✅ | —  |  — | ✅ | ✅ | ✅¹ |

¹ Steam 渠道启动前将 `load\EndSteam` 中的本地渠道文件复制覆盖到游戏目录，再直接运行 `Endfield.exe`；下载、更新和修复由 Steam 管理。

- [x] 终末地、方舟多账号无感切换
- [x] 游戏下载、更新和版本检测
- [x] 联动软件启动
- [x] 自定义参数启动
- [x] 森空岛签到

## 项目结构

```text
XelLauncher/
├── docs/                         # 中英文 Wiki 文档
├── Forms/                        # WinForms 页面、弹窗与 UI 控件
├── Helpers/                      # 应用服务、启动/更新逻辑、存储、本地化与通用工具
├── load/                         # 切服用资源文件
│   ├── ArkBilibili/              # 明日方舟 Bilibili 服
│   ├── ArkOfficial/              # 明日方舟官服
│   ├── EndBilibili/              # 终末地 Bilibili 服
│   ├── EndGlobal/                # 终末地国际服
│   ├── EndOfficial/              # 终末地官服
│   ├── EndPlay/                  # 终末地 Google Play 服
│   └── EndSteam/                 # 终末地 Steam 服（手动提供）
├── Models/                       # 配置、游戏、账号与更新数据模型
├── Properties/                   # .resx 资源与发布配置
├── redist/                       # 可再发行运行库/安装资源
├── Resources/
│   ├── i18n/                     # 本地化资源
│   └── Icon/                     # 应用与游戏图标
├── extern/
│   └── Hi3Helper.Plugin.Hypergryph/  # 游戏下载/更新插件（Git 子模块，固定提交）
├── Program.cs                    # 程序入口
├── XelLauncher.csproj            # .NET 项目文件
└── XelLauncher.sln               # Visual Studio 解决方案
```

## 从源码构建

需要 Windows、Git，以及 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)（含 Windows 10.0.17763 目标包）。仓库通过 Git 子模块引用 [Hi3Helper.Plugin.Hypergryph](https://github.com/misaka10843/Hi3Helper.Plugin.Hypergryph)，提交固定为 `b82ca266f4cab718251efbf4fc42a7cbab312e88`（标签 `Endfield@v1.3.3` / `Arknights@v1.3.3`）。该提交同时锁定其嵌套子模块 `Hi3Helper.Plugin.Core` 与 `SevenZipExtractor`（含构建所需的 `7z.dll`）。不要直接跟踪插件仓库的 `main`。当前启动器源码依赖该版本公开的 Google Play 预设名 `EndfieldPlayPresetConfig`，以及插件工作目录中的未完成更新状态。

```powershell
git clone --recurse-submodules https://github.com/lTinchl/Xel-Launcher.git
cd Xel-Launcher
```

若克隆时未带 `--recurse-submodules`：

```powershell
git submodule update --init --recursive
```

确认 `extern\Hi3Helper.Plugin.Hypergryph\Hi3Helper.Plugin.Core\Hi3Helper.Plugin.Core.csproj` 与 `extern\Hi3Helper.Plugin.Hypergryph\SevenZipExtractor\SevenZipExtractor\Lib\7z.dll` 存在后：

```powershell
dotnet restore XelLauncher.sln
dotnet build XelLauncher.sln -c Release
dotnet publish XelLauncher.csproj -c Release
```

发布产物在 `bin\Release\win-x64\publish\`。单文件发布会把 `7z.dll` 复制到 `publish\Lib\7z.dll`。

可用 MSBuild 属性 `HypergryphPluginRoot` 指向另一份相同提交的检出，但不需要、也不应依赖原作者机器上的 `H:\Vs Project\...` 布局。启动器工程位于仓库根目录，会忽略 `Tests`、`Tools`、`extern` 以及任意子目录中的 `bin`/`obj`，以免把其他子工程或其编译产物编进启动器。

> [!CAUTION]
> 请勿将游戏根目录与某讯 ACE 反作弊放在同一磁盘下。此操作可能导致启动器无权读取游戏目录，无法切服。
>
> 配置文件缓存在 `C:\Users\用户名\AppData\Local\XelLauncher\config.json`，如需重置软件请删除此文件。
>
> 账号备份默认保存在 `C:\Users\用户名\AppData\Local\XelLauncher\AccountBackups`，如需重置账号请删除此目录。

## 特别鸣谢

- UI 框架：[AntdUI](https://github.com/AntdUI/AntdUI)
- 思路来源：[2 分钟教会你明日方舟 PC 端官服-B 服互转](https://www.bilibili.com/video/BV1VHFRzoE7T/?spm_id_from=333.337.search-card.all.click&vd_source=ec94b95a235413f9ad5d2ccb4597ac9f)
- 账号无感切换：[明日方舟 PC 端多账号无感切换教程](https://www.bilibili.com/video/BV1dgcsz1EjM/?share_source=copy_web&vd_source=5d993adf522c16219536a4e8a61f8484)
- 游戏下载更新相关：[Hi3Helper.Plugin.Hypergryph](https://github.com/misaka10843/Hi3Helper.Plugin.Hypergryph)

## 免责声明

- 本项目为非官方工具，与鹰角网络 (Hypergryph) 及其旗下组织/团体/工作室没有任何关联。游戏图片与数据版权归各自权利人所有。
- 此工具不会将您的账号文件与登录凭证上传至互联网，仅用于本地客户端。如担心账号安全请酌情使用，使用本工具造成的任何后果由使用者自行承担。
