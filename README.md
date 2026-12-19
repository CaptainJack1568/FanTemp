<p align="center"><img src="src/FanTemp/resources/assets/app.png" width="64" alt=""></p>
<h1 align="center">FanTemp</h1>
<p align="center"><strong>Windows 桌面与任务栏硬件监控 · 自定义风扇曲线</strong></p>
<p align="center">简体中文　·　<a href="README.en.md">English</a></p>
<p align="center">
  <strong>V1.1.0 · Windows x64</strong>　·　<a href="https://github.com/CaptainJack1568/FanTemp/releases/download/v1.1.0/FanTemp-V1.1.0-Portable-win-x64.zip"><strong>下载便携版</strong></a>　·　<a href="https://github.com/CaptainJack1568/FanTemp/releases/tag/v1.1.0">版本说明</a>　·
  <a href="PORTABLE.md">使用说明</a>
</p>

在桌面看 CPU、GPU 温度和转速，在任务栏留几项常用读数。需要调速时，打开同一个设置面板，就能为支持的风扇接口选择温度源、编辑曲线并预览输出。

<p align="center">
  <img src="docs/images/panel-zh.png" width="30%" alt="桌面面板显示 CPU、GPU 的使用率、温度和转速">
  <img src="docs/images/fans-zh.png" width="58%" alt="风扇控制按主板和显卡型号分组，显示每个可调接口的转速和控制方式">
</p>
<p align="center"><em>桌面面板与风扇控制列表。图中读数为模拟数据，接口名称和接线仅作示例。</em></p>

## 第一次使用

1. 确认已安装 [.NET 10 桌面运行时 x64](https://dotnet.microsoft.com/zh-cn/download/dotnet/10.0)。便携版不含运行时。
2. 将 `FanTemp-V1.1.0-Portable-win-x64.zip` 完整解压到可写文件夹。保留同级的 `resources`，双击 `FanTemp.exe`。程序会请求管理员权限，设置和历史记录保存在 `data`。
3. 右击面板或托盘图标，打开 **设置面板 → 监控项显示**，分别为主界面和任务栏选择项目。想看风扇转速或 FPS 时，勾选对应项目并点击 **应用**。

**只看数据时，保持风扇控制关闭即可。** 新配置默认不接管风扇。右键菜单的 **语言/Language** 支持简体中文、繁体中文、英语、德语、西班牙语、法语、日语、韩语和俄语。

## 选择监控来源

| 想看什么 | 在哪里设置 |
| --- | --- |
| CPU 封装温度、GPU 核心或热点温度 | 在 **硬件与系统** 选择设备与可用的测温点。CPU 频率默认显示整体速度，电压默认优先显示 VID。 |
| CPU 风扇、机箱风扇或水泵转速 | 在 **硬件与系统** 选择测速接口。更换显示来源不会改变风扇控制规则。 |
| 网速、磁盘读写、内存和显存 | 在 **监控项显示** 选择项目和顺序。自动模式汇总在线物理网卡和物理磁盘。也可在 **硬件与系统** 指定单个设备。 |
| 游戏或日常桌面的 FPS | 启用 **实时帧率**。随包的 PresentMon 先看前台应用，再看桌面合成事件。没有足够的新帧时显示 `--`。 |

## 为一个风扇设置温控曲线

在 **设置面板 → 风扇控制** 选择标准、静音、性能或游戏模式，核对设备和接口后点击 **编辑**。可以交给硬件自动控制，也可以指定固定输出或温控曲线。

![温控曲线编辑器，横轴为温度，纵轴为输出百分比](docs/images/curve-zh.png)

图中选中了 **50°C、40%** 的节点，橙色标记处的预览输出为 **47%**。拖动节点可以调整曲线。同一接口绑定多个温度源时，取各条曲线请求的最高输出。编辑后勾选 **启用自动控制**，点击 **应用** 并核对变更。可用 `.preset` 保存单条曲线，或用 `.tfc` 备份四个模式。

> [!WARNING]
> 调速前请对照主板说明和 BIOS 核实接线、最低稳定输出及散热保护，并关闭其他控制同一接口的软件。可用接口取决于硬件与驱动，部分主板需要 PawnIO。控制页的 `0 RPM` 也可能表示未匹配到测速信号。异常时选择 **风扇控制 → 停止控制** 并检查实际转速。程序崩溃或驱动故障后无法保证恢复硬件控制。

本地监控和调速无需启用联网插件或网页版。部分插件请求与网速测试跳过 HTTPS 证书校验，建议暂不使用。网页版使用 HTTP，默认未设密码，请勿直接暴露到公网。详见[使用说明](PORTABLE.md)。

## 从源码构建

在 Windows x64 安装 .NET 10 SDK 和 PowerShell 7，在项目根目录执行以下命令。首次构建需要从 NuGet 下载依赖。

```powershell
dotnet build FanTemp.slnx -c Release
./build-portable.ps1
```

`发布/` 中只保留最新的便携包和源码包。只想生成解压目录时，运行 `./build-portable.ps1 -BuildOnly`，输出位于 `dist/`。更多细节见[开发与维护指南](DEVELOPMENT.md)。

以下测试使用模拟数据和离屏界面。请在目标硬件上单独核实传感器、调速和异常恢复。

```powershell
dotnet run --project tests/FanTemp.FanControl.Tests -c Release
dotnet run --project tests/FanTemp.Runtime.Tests -c Release
dotnet run --project tests/FanTemp.UI.Tests -c Release
```

## 开源许可与致谢

FanTemp 基于 [LiteMonitor](https://github.com/Diorser/LiteMonitor) 和 [FanCtrl](https://github.com/lich426/FanCtrl) 独立改编，使用 [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) 与 [PresentMon](https://github.com/GameTechDev/PresentMon)。应用图标和托盘动画素材来自 FanCtrl。项目采用 [GNU GPL v3](LICENSE)，各组件的许可及作者信息见[第三方声明](THIRD-PARTY-NOTICES.md)。
