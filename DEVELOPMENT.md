# FanTemp 开发与维护指南

适用版本 **V1.1.0** · Windows x64 · C# / .NET 10 / WinForms

FanTemp 在桌面面板和任务栏展示硬件状态，在设置页管理风扇。新开发者可以先运行模拟测试，再沿一条设置从编辑、保存到应用的路径阅读代码。

[构建与测试](#1-第一次接手项目) · [代码导航](#2-从任务找到代码) · [数据保存与恢复](#3-便携目录与配置生命周期) · [设置生效流程](#4-设置如何从编辑变为生效) · [转速与控制](#5-风扇控制的三个边界) · [维护与排查](#6-常见维护任务与排查) · [打包检查](#7-打包与交付检查)

本文放在项目根目录，所有链接相对本文件。用户操作见 [便携版说明](PORTABLE.md)，构建概览见 [README](README.md)，上游来源和许可见 [第三方说明](THIRD-PARTY-NOTICES.md) 与 [LICENSE](LICENSE)。

## 1. 第一次接手项目

在 Windows x64 上安装 .NET 10 SDK 和 PowerShell 7。打开 [FanTemp.slnx](FanTemp.slnx) 所在目录。首次还原需要可用的 NuGet 源或已缓存的依赖。下列命令使用 PATH 中的 `dotnet`。

```powershell
dotnet --version
dotnet restore FanTemp.slnx
dotnet build FanTemp.slnx -c Release --no-restore
dotnet run --project tests/FanTemp.FanControl.Tests -c Release --no-build
dotnet run --project tests/FanTemp.Runtime.Tests -c Release --no-build
dotnet run --project tests/FanTemp.UI.Tests -c Release --no-build
```

三个测试项目都是控制台程序，逐个检查退出码和测试输出。UI 测试需要支持 WinForms 的 Windows 环境，会把离屏截图写到自己的构建目录。以上命令无需启动主程序或实际接管风扇。

如果当前工作区已备好本地 SDK，而 `dotnet --version` 显示其他主版本，可将上述命令的 `dotnet` 换成 `.\.tools\dotnet\dotnet.exe`。源码 ZIP 不含 SDK。

| 测试入口 | 主要覆盖 | 适合验证的改动 |
| --- | --- | --- |
| [FanControl.Tests](tests/FanTemp.FanControl.Tests/Program.cs) | 规则校验、曲线、回差、导入导出 | 温控计算和文件格式。可在命令末尾追加 `--` 和一个或多个 `.preset` 文件路径 |
| [Runtime.Tests](tests/FanTemp.Runtime.Tests/Program.cs) | 模拟硬件、延迟写入、停止与失败处理 | 通道生命周期和故障恢复。该项目直接编入运行时代码，见 [项目文件](tests/FanTemp.Runtime.Tests/FanTemp.Runtime.Tests.csproj) |
| [UI.Tests](tests/FanTemp.UI.Tests/Program.cs) | 语言、设置页、确认流程、测速显示、托盘帧 | 界面交互和资源。重点用例见 [FanReviewChecks](tests/FanTemp.UI.Tests/FanReviewChecks.cs) 和 [FanSpeedChecks](tests/FanTemp.UI.Tests/FanSpeedChecks.cs) |

**实机调试前**先检查正在使用的程序目录及控制状态。主程序会请求管理员权限，已保存且绑定仍有效的自动控制可能在启动后恢复。需要只读排查时使用独立的全新解压目录，保持自动控制关闭，不点击“临时测试”。不要同时运行多个调速工具。

## 2. 从任务找到代码

[主程序](src/FanTemp/FanTemp.csproj) 目标为 `net10.0-windows`，引用 LibreHardwareMonitorLib 0.9.7-pre686 和 [风扇控制库](src/FanTemp.FanControl/FanTemp.FanControl.csproj)。控制库目标为 `net10.0`，只处理模型、计算和文件交换。硬件访问和 WinForms 界面都在主程序中。

| 要改的功能 | 从这里开始 | 继续跟踪 |
| --- | --- | --- |
| 启动、单实例、异常、退出 | [Program.cs](src/FanTemp/src/System/Program.cs) | [MainForm_Transparent.cs](src/FanTemp/src/UI/MainForm_Transparent.cs) 加载设置、语言、历史与插件，启动风扇状态观察，关闭时保存并释放 |
| 监控采集与面板刷新 | [HardwareMonitor.cs](src/FanTemp/src/System/HardwareMonitor.cs) | [UIController.cs](src/FanTemp/src/UI/UIController.cs)、[UILayout.cs](src/FanTemp/src/UI/UILayout.cs)、[UIRenderer.cs](src/FanTemp/src/UI/UIRenderer.cs) |
| 任务栏、右键菜单、托盘动画 | [TaskbarForm.cs](src/FanTemp/src/UI/TaskbarForm.cs)、[MenuManager.cs](src/FanTemp/src/UI/MenuManager.cs) | [TrayFanAnimation.cs](src/FanTemp/src/UI/Helpers/TrayFanAnimation.cs) 管理 8 帧。旋转表示控制状态，动画速度不代表实测转速 |
| 设置窗口与通用控件 | [SettingsForm.cs](src/FanTemp/src/UI/SettingsForm.cs) | [SettingsBase.cs](src/FanTemp/src/UI/Settings/SettingsBase.cs)、[SettingsUIBuilder.cs](src/FanTemp/src/UI/Settings/SettingsUIBuilder.cs)、[LiteUI.cs](src/FanTemp/src/UI/Controls/LiteUI.cs) |
| 风扇列表和单通道编辑 | [FanPage.cs](src/FanTemp/src/UI/Settings/FanPage.cs)、[FanPage.Editor.cs](src/FanTemp/src/UI/Settings/FanPage.Editor.cs) | 两个文件属于同一个 `FanPage` 类。曲线交互见 [FanCurveEditor.cs](src/FanTemp/src/UI/Controls/FanCurveEditor.cs)，应用前核对见 [FanReview.cs](src/FanTemp/src/UI/FanReview.cs) |
| 风扇规则与硬件输出 | [FanSettings.cs](src/FanTemp.FanControl/FanSettings.cs)、[FanEngine.cs](src/FanTemp.FanControl/FanEngine.cs) | [FanActions.cs](src/FanTemp/src/Core/Actions/FanActions.cs) 协调应用，[FanRuntime.cs](src/FanTemp/src/System/HardwareServices/FanRuntime.cs) 采样与判定，[FanRuntimeOutputs.cs](src/FanTemp/src/System/HardwareServices/FanRuntimeOutputs.cs) 写入和交还 |
| 语言、主题和插件 | [LanguageManager.cs](src/FanTemp/src/Core/LanguageManager.cs)、[ThemeManager.cs](src/FanTemp/src/Core/ThemeManager.cs)、[PluginManager.cs](src/FanTemp/src/Plugins/PluginManager.cs) | [resources](src/FanTemp/resources) 存放可编辑资源和编译用图标。插件模板和用户启用的插件实例分开保存 |

本地 `LiteMonitor-1.3.6/` 与 `FanCtrl-1.8.0/` 供核对上游行为。正常构建、基础测试和运行均不依赖这两份原稿。修改产品代码时从 `src/` 和 `tests/` 入手。

### 硬件读数与刷新

主程序和运行时测试使用同一版 [LibreHardwareMonitorLib 0.9.7-pre686](https://www.nuget.org/packages/LibreHardwareMonitorLib/0.9.7-pre686)。这个预览版已包含 [Panther Lake 识别](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/pull/2332)。升级时同步核对两个项目、第三方声明和便携包内的运行库。具体传感器仍取决于驱动、固件和访问权限。

- [SensorMap.cs](src/FanTemp/src/System/HardwareServices/SensorMap.cs) 只映射首选显卡。自动选择优先已识别的独显。首次更新后检查传感器，之后每 3 秒检查通道变化，每 5 秒检查硬件库已枚举的显卡。复用硬件库的 D3DKMT 与厂商数据，比较同卡 D3D 引擎、媒体引擎和核心活动率，取最大有效值。引擎可以并行运行，不能累加。[WindowsGpuEngines.cs](src/FanTemp/src/System/HardwareServices/WindowsGpuEngines.cs) 按 PnP 设备实例解析适配器 LUID，按需读取 GPU Engine 通配计数。相同物理引擎上各进程去重后汇总，不同引擎取最高值。无法精确匹配时仅保留同一张卡的硬件库读数。设备管理器报告 D1 至 D3 时跳过监控线程的驱动查询，作废旧的温度、频率、功率、电压、显存和风扇值。风扇控制运行时保持独立。
- GPU 时钟只选当前核心或图形时钟，内部和历史存储使用 MHz。对照 Argus 0.9.1 的 monitor_projection，CPU/GPU 在主面板、任务栏和趋势图默认显示两位小数的 GHz，面板与任务栏可指定整数 MHz。校准与硬件树保留 MHz。CPU/GPU 功耗小于 1 W 的正值保留三位，1 至不足 10 W 保留一位，10 W 以上取整。显存优先使用 WDDM 专用驻留量与对应容量，Intel 核显优先共享内存，缺少完整数据时使用同卡驱动的已用量和总量。显存控制器活动率不能代替容量比例。
- [GpuTelemetry.cs](src/FanTemp/src/System/HardwareServices/GpuTelemetry.cs) 按传感器类型区分功率、电压和百分比。独显功耗依次选板卡、封装、实时 PPT 和核心。AMD 沿用现有型号分类，无法判断为独显及 RX Vega 时仅接受图形核心功耗。参照 Argus 0.9.1 的处理，DEV_13C0、DEV_164E 的图形功耗范围未确认，留空。NVIDIA 缺少直接功耗时，[NvidiaPowerSamples.cs](src/FanTemp/src/System/HardwareServices/NvidiaPowerSamples.cs) 调用系统驱动的 [nvmlDeviceGetSamples](https://docs.nvidia.com/deploy/nvml-api/620/api/group__nvmlDeviceQueries.html)，优先按 Windows 提供的 PCI 总线地址定位显卡。没有可用地址时才按唯一同名适配器匹配。取最近一秒有效总功耗的均值并将毫瓦转为瓦。无法匹配或没有有效样本时不估算。GPU 电压默认隐藏，使用现有监控项配置机制。
- [PerformanceCounterManager.cs](src/FanTemp/src/System/HardwareServices/PerformanceCounterManager.cs) 优先使用 [WindowsCpuCounters.cs](src/FanTemp/src/System/HardwareServices/WindowsCpuCounters.cs)。CPUID 报告可靠的固定时钟基准时，用所有处理器组的空闲周期差计算忙碌比例，与 Windows 忙碌时间交叉检查。CPU 功耗复用硬件库的能量差分，封装优先，缺失时使用核心总功耗。
- `PreferredCpuClock` 默认为空，表示整颗 CPU 的速度。启用系统计数器时，取 Processor Information 的 `_Total`，用原始计数 33 的增量除以 34 的增量得到 MHz。PCW 属于非公开布局，只接受已校验的记录。不支持时依次尝试命名计数器与硬件库。关闭系统计数器后自动模式只用硬件库，逐核均值要求覆盖所有物理核心。当前硬件库缺少逐核同步的有效频率和 C0 活跃比例，未使用 Argus 的混合架构活动加权。
- [CpuClockTopology.cs](src/FanTemp/src/System/HardwareServices/CpuClockTopology.cs) 按 Windows 报告的能效等级识别异构分组，结合 Intel 的 L3 覆盖范围区分低功耗能效核。按 NUMA 节点和节点内序号匹配计数器。单一架构只查询总项。混合架构每轮一次查询同时取得总项和各逻辑处理器读数。频率框固定在左列，只有性能核和至少一种能效核均可读时才开放选择。手选 `P`、`E`、`LP` 直接使用该组 Windows 有效逻辑处理器频率的算术平均值，排除节点小计。已支持的组当轮缺样时返回空，机器不支持该组时按自动模式处理，保留配置。
- [SystemHardwarPage.cs](src/FanTemp/src/UI/Settings/SystemHardwarPage.cs) 区分温度来源列表暂不可读和扫描成功但结果为空。前者随页面刷新重试，跳过展开中的下拉框。后者才可将未找到的偏好显示为「未匹配」。更换显卡或磁盘后等待新设备的列表，不能沿用旧设备的选项。
- 物理内存用 [GlobalMemoryStatusEx](https://learn.microsoft.com/windows/win32/api/sysinfoapi/nf-sysinfoapi-globalmemorystatusex) 同次读取总量与可用量，缺失时再用硬件库。显示硬件详情时另刷新原始内存传感器。电池充放电方向由当次传感器名称决定。
- [NetworkRates.cs](src/FanTemp/src/System/HardwareServices/NetworkRates.cs) 通过 [GetIfTable2](https://learn.microsoft.com/windows/win32/api/netioapi/nf-netioapi-getiftable2) 一次读取 Windows x64 接口表。按 LUID 和 GUID 核对前后设备，对 OutOctets、InOctets 分别取非负字节差，合计后除以单调时钟实测秒数。自动仅合计系统标为在线硬件的非回环、非过滤接口，手选按 GUID 限定单卡。与 Argus 0.9.1 的概览相比，自动模式排除虚拟网卡，避免 VPN 内外两层叠加。接口表读取失败不推进计时，新接口和超过 35 秒的间隔只建立基线。
- [NetworkManager.cs](src/FanTemp/src/System/HardwareServices/NetworkManager.cs) 将显示 IP 的缓存与网速采样分开。累计值使用字节增量，不乘回舍入后的速率。切换统计范围会重建基线，不改写既有历史。可按设置从累计量中一次性扣除系统 SMB 估算值。手选单卡时，不能保证全机 SMB 流量都经过该卡。
- [HardwareValueProvider.cs](src/FanTemp/src/System/HardwareServices/HardwareValueProvider.cs) 将已启用的网络上传、下载、今日流量、磁盘读写和 FPS 与 CPU、GPU 指标放入同一轮采样结果。面板和任务栏直接读取该结果，包括真实零值和空值，避免显示时再次等待硬件锁。回归检查见 [MonitorChecks.cs](tests/FanTemp.UI.Tests/MonitorChecks.cs)。
- [CpuVoltage.cs](src/FanTemp/src/System/HardwareServices/CpuVoltage.cs) 使用 `PreferredCpuVoltage` 选择来源。空值代表自动，依次采用 VID、CPU VR VOUT、Vcore、其他核心电压。手选值为 `VID`、`VOUT`、`Vcore` 或 `Core`，指定来源缺失时返回空。面板和任务栏在同一轮复用数值，名称跟随实际来源，用户自定义标签优先。
- VID 参考 Argus 0.9.1 的逐物理核取最大值规则。每轮只检查硬件库当前激活的电压传感器，防止失活测点保留旧峰值。Intel 的逐核电压索引从 1 开始，接受 0.1～2.0 V。AMD 的 `Core #n VID` 仅在家族 17h、18h 和型号低于 60h 的 19h 上采用，范围为 0.1～1.55 V。无有效逐核值时才采用处理器报告的 VID。聚合直接使用硬件库提供的电压，不额外读取寄存器。硬件库与 Argus 的底层解码和采样时点可能不同。
- [DiskManager.cs](src/FanTemp/src/System/HardwareServices/DiskManager.cs) 在同型号磁盘的选项中附加设备标识。自动读写使用 Windows `PhysicalDisk(_Total)` 原始字节差与实际间隔。读、写分别校验，计数倒退或间隔超过 35 秒时不计算速率。单项异常不会将整机总量切换成一块盘。选定某盘后只取该物理盘。对目标盘温度采样间隔为 30 秒。启用告警且达到阈值时缩短至 5 秒。只用新样本确认持续超温，切换目标盘清除计时。手选盘优先用同盘 PhysicalDisk 原始字节计数差计算速率。温度采样前检查设备电源状态，可判断空闲的非 NVMe 盘沿用上次读数，不把缓存当作新的告警确认样本。无法取得同盘计数时才用硬件库直接更新。风扇曲线有独立采样周期。
- [SensorTemperature.cs](src/FanTemp/src/System/HardwareServices/SensorTemperature.cs) 统一读取有效摄氏温度。监控优先使用 CPU 封装、Tctl/Tdie 等处理器读数，缺少时使用有效核心最高温。GPU 自动显示仅用核心，告警缺少核心时仍可检查热点。主板优先系统和主板温度，排除有明确供电或内存标识的通道。初筛匿名主板通道的温度范围与已选通道分开，已选通道可读到 125°C。启用温度告警时即使相应面板项隐藏，CPU、首选 GPU 和主板仍按需刷新。风扇控制仍按所选温度源和独立的安全检查运行。
- [SystemHardwarPage.cs](src/FanTemp/src/UI/Settings/SystemHardwarPage.cs) 在展开温度下拉时只读最近的传感器快照。显示设置保存在 PreferredCpuTemp、PreferredGpuTemp、PreferredMoboTemp 和 PreferredDiskTemp。空值为自动，CPU.MaxCore 表示实时最高核心，具体测点使用传感器标识。唯一匹配的旧主板选项可保留。设备变更时重置相应测点。监控、任务栏和历史共用本轮显示值，GetAlertTemperature 单独读取默认告警测点，调速规则不引用显示设置。
- 面板、任务栏、历史记录及风扇页复用同一轮的转速。排除 65535 RPM 未接线标记。首次读取时无转速，稍后才出现唯一可用的在转通道时，允许自动绑定到 CPU 风扇显示。仅用于监控，不能推断调速通道。
- [FpsCounter.cs](src/FanTemp/src/System/HardwareServices/FpsCounter.cs) 按需启动 [PresentMon 2.6.1](https://github.com/GameTechDev/PresentMon/releases/tag/v2.6.1) 控制台程序。按进程和交换链解析 `--v1_metrics` 的十列输出，取前台进程最近一秒内提交最频繁的单条交换链，以相邻帧间隔数除以经过的秒数。无匹配时检查焦点子窗口和同名直接子进程。进入设置时可沿用仍有新帧的上一个前台进程。最后使用 dwm.exe 实际提交事件，禁止借用无关后台程序或屏幕刷新率。超过 1.5 秒无新帧的交换链不参与选择。无有效样本返回空值。连续 15 秒没有请求时停止采集，覆盖历史记录约 10 秒的采样间隔。更换版本需核对命令行、列顺序、许可证和打包脚本的 SHA-256。
- 面板和任务栏只在格式化时将温度和百分比取整。数值、颜色和进度条来自同一读数，零值不填充。内存容量显示到 0.1 GB，速率按 KB/s、MB/s、GB/s 分别保留零、一、两位小数。
- [HorizontalLayout.cs](src/FanTemp/src/UI/HorizontalLayout.cs) 按任务栏实际字体测量格式化后的文本。双行列宽由最宽标题、设定间距和最宽数值（含单位）相加得到。隐藏标题的行不加标题间距。只有任务栏网络上传、下载和磁盘读写按三位数字加单位（默认样本为 `999MB`）预留宽度，超过后保留各自实测最大宽度，重新创建布局时重算。独立横条仍按样本预留宽度。主面板标题由 [UIRenderer.cs](src/FanTemp/src/UI/UIRenderer.cs) 绘制应用图标及纯文本名称，托盘动画单独维护。
- [UIController.cs](src/FanTemp/src/UI/UIController.cs) 使用单调时钟按原计划时间推进，默认每 1000 ms 启动一次采样，严重延误时重设下一次时间。一次只有一个采集任务。切换焦点、拖动、隐藏主面板或只显示任务栏都不会改变用户选择的周期。仅为可见界面绘制，风扇调速和磁盘测温仍保留各自周期。
- 首屏先建立 CPU 原生计数基线，按需启动 FPS。硬件库先打开 CPU、显卡、内存和网络，预热网卡及显卡计数，在同一棵硬件树上继续发现主板、控制器、存储和电池。仅在扫描期间及首次完整采样后的下一次刷新将间隔上限设为 250 ms。硬件就绪会通知已有的界面定时器。预览只发布数值副本，完整映射后才开放风扇控制，正式采样后才记录历史和检查温度告警。回归检查见 [StartupChecks.cs](tests/FanTemp.UI.Tests/StartupChecks.cs) 和 [CpuReadingChecks.cs](tests/FanTemp.UI.Tests/CpuReadingChecks.cs)。
- [HardwareMonitor.cs](src/FanTemp/src/System/HardwareMonitor.cs) 在既有硬件锁内将启用的 CPU 负载、频率、功耗、温度和 GPU、内存、主板温度等读数一并取出。界面与历史记录复用本轮独立副本，缺失值在本轮保持为空。硬件设备依次取样，两个独立程序的采集时刻和平均区间可能不同。
- [CalibrationSampler.cs](src/FanTemp/src/System/HardwareServices/CalibrationSampler.cs) 低频读取硬件和驱动报告的上限。[HardwareCalibration.cs](src/FanTemp/src/Core/HardwareCalibration.cs) 按手动、自动、默认的顺序确定功耗、频率和转速的进度条上限。只有手动值写入配置，实时峰值不修改量程。

### “已开机”如何计时

[InfoService.cs](src/FanTemp/src/System/InfoService/InfoService.cs) 启动时异步校准一次。[SystemUptime.cs](src/FanTemp/src/System/InfoService/SystemUptime.cs) 读取包含睡眠和休眠的 [GetTickCount64 计时](https://learn.microsoft.com/windows/win32/sysinfo/windows-time)，逆序查看系统日志 Kernel-Boot 事件 27。跳过休眠恢复记录，完整启动沿用系统计时，快速启动扣除本次开机前的累计时间。后续按分钟显示，无需反复查询日志。日志缺失或不可读时回退到内核累计时间，快速启动后可能跨次累计。

对应回归测试见 [FanSpeedChecks.cs](tests/FanTemp.UI.Tests/FanSpeedChecks.cs)、[TemperatureChecks.cs](tests/FanTemp.UI.Tests/TemperatureChecks.cs)、[FpsChecks.cs](tests/FanTemp.UI.Tests/FpsChecks.cs)、[GpuChecks.cs](tests/FanTemp.UI.Tests/GpuChecks.cs)、[DiskChecks.cs](tests/FanTemp.UI.Tests/DiskChecks.cs)、[MonitorChecks.cs](tests/FanTemp.UI.Tests/MonitorChecks.cs) 和 [UptimeChecks.cs](tests/FanTemp.UI.Tests/UptimeChecks.cs)。实机复核重点是开机后直接运行游戏、机械盘空闲时的响应、Panther Lake 各传感器、快速启动与睡眠或休眠恢复。

## 3. 便携目录与配置生命周期

### 新包为什么只有三项

[打包脚本](build-portable.ps1) 仅生成依赖系统 .NET Desktop Runtime 10 x64 的轻量便携版。应用和第三方库合并为单文件 `FanTemp.exe`，关闭代码裁剪。语言、主题、插件模板、PresentMon 和许可保留在 `resources`，便于独立维护。脚本从 [PORTABLE.md](PORTABLE.md) 生成中英文纯文本说明。发布包不带开发机的用户数据。

```text
FanTemp/
├── FanTemp.exe
├── 使用说明(必读) - README.txt
├── resources/
│   ├── lang/
│   ├── themes/
│   ├── plugins/
│   ├── PresentMon/
│   └── licenses/
└── data/                         首次写入时创建
    ├── settings.json
    ├── HardwareHistory.json
    ├── TrafficHistory.json
    └── FanTemp_Error.log         发生相应异常且记录成功时才有
```

[PortablePaths.cs](src/FanTemp/src/Core/PortablePaths.cs) 以 `AppContext.BaseDirectory` 定位数据目录。用快捷方式从其他目录启动时，仍然读取当前程序旁边的 `data`。每个解压目录有自己的一份数据。根目录中的旧版 JSON 不会自动导入。

| 数据文件 | 内容 | 创建和保存时机 |
| --- | --- | --- |
| `data/settings.json` | 语言、主题选择、窗口和任务栏设置、监控项、插件实例、四套风扇方案和本机确认信息 | 在设置窗口完成“应用”或“确定”后保存，部分菜单操作也会保存。主窗体正常关闭时再次保存 |
| `data/HardwareHistory.json` | 支持且已启用的硬件指标历史 | [HardwareHistoryLogger.cs](src/FanTemp/src/Core/HardwareHistoryLogger.cs) 限制采样间隔为至少 10 秒，按分钟聚合，保留 7 天。有采样时按约 5 分钟的间隔安排保存，正常关闭时写入当前数据 |
| `data/TrafficHistory.json` | 按日记录的上传、下载统计 | [TrafficLogger.cs](src/FanTemp/src/Core/TrafficLogger.cs) 负责读写，[SystemOptimizer.cs](src/FanTemp/src/System/HardwareServices/SystemOptimizer.cs) 在定期维护时触发保存，正常关闭时也会保存 |
| `data/FanTemp_Error.log` | 程序异常记录和风扇故障记录 | [Program.cs](src/FanTemp/src/System/Program.cs) 记录异常堆栈。[FanActions.cs](src/FanTemp/src/Core/Actions/FanActions.cs) 对观察到的每次风扇故障追加一行，包含故障时间、原因以及可用的通道、温度源、读数和采样时间 |

### 读取、保存和恢复

1. [Settings.cs](src/FanTemp/src/Core/Settings.cs) 提供当前配置与深拷贝。[SettingsHelper.cs](src/FanTemp/src/Core/SettingsHelper.cs) 先尝试读取主文件，失败时读取同名 `.bak`，再失败则使用默认值。主设置文件未能读取时，即使备份曾启用自动控制，本次也强制停用。主文件能读取但风扇结构无效时，只重置风扇配置。
2. 三类 JSON 各自先写同目录的 `.tmp`。已有主文件时，程序尝试将上一份复制为 `.bak`，再用临时文件替换主文件。首次保存通常没有备份。备份只保留最近一份，复制失败也可能继续保存。`.tmp` 不参与启动恢复。
3. 备份整套使用环境时，先停止风扇控制、核实已交还并正常退出，再复制 `data/` 和自行修改过的资源。选用的主题名在设置里，主题文件本身在 `resources/themes/`。排错时只提供脱敏信息，设置可能含网页服务口令或插件参数，勿将真实配置、备份和日志提交到仓库。
4. 只分享风扇方案时优先使用 [FanBackup.cs](src/FanTemp.FanControl/FanBackup.cs) 的 `.tfc` 格式。它保存四套方案，载入后默认停用，不授予硬件控制权限。单条曲线用 `.preset`。载入后需核对通道和温度源。

### 修改风扇字段时要验证两种文件

以增加一项曲线参数为例，先检查 `FanRule` 的默认值、`DeepClone` 和 `IsValid`，再核对编辑器、预览、运行时求值以及两条保存路径。

| 路径 | 当前约定 | 最小回归用例 |
| --- | --- | --- |
| 应用设置 `settings.json` | `SettingsHelper` 读写整个 `Settings`。风扇配置在 `Fans` 下，`Profiles` 必须有四项，`Mode` 是 0～3 的索引。同一方案内控制通道不能重复，同一通道内温度源不能重复 | 用非默认值编辑，验证取消不生效、应用后重新加载仍保留该值。另测风扇结构无效时其他设置仍能读出 |
| 导出方案 `.tfc` | 文件格式版本为 `1`，独立于应用版本。文件最大 4 MiB。读取时校验产品标记、格式版本和方案，拒绝重复字段、未知字段或缺失的必填字段。导出省略 `Enabled`，导入强制停用 | 用四套不同的方案导出再读回，逐项比较数据，并验证缺字段、坏数据和启用标志的处理 |

`FanBackup.ConfigureFields` 会把嵌套模型中除 `FanSettings.Enabled` 外的可序列化属性标成必填。新增属性可能使此前导出的同格式文件无法读取。修改模型时要明确文件格式的处理方式，并补测试。单条曲线由 [FanPreset.cs](src/FanTemp.FanControl/FanPreset.cs) 的 `Read` 和 `Write` 处理，与整套方案的格式相互独立。

## 4. 设置如何从编辑变为生效

以“修改温控曲线并点应用”为例，可沿以下调用顺序设置断点。

1. `SettingsForm` 从当前 `Settings` 深拷贝出草稿。`FanPage` 和编辑器操作草稿中的 `Fans`。取消时丢弃尚未提交的改动。**临时测试会实际调速**，需要单独确认，约 5 秒后结束并尝试恢复。
2. `SettingsForm.ApplySettings` 判断风扇配置是否改变。存在改动且启用控制时，`FanActions.Confirm` 校验方案、设备、允许范围及温度源，显示核对页。返回修改保留草稿。确认时重新核对当前硬件快照。
3. [SettingsChanger.Merge](src/FanTemp/src/Core/Actions/SettingsChanger.cs) 把草稿合并到当前设置的副本，保留运行期间变化的统计值等字段。`pending.TrySave()` 失败时提示错误并返回，未提交的新方案不进入运行时。
4. 保存成功后才合并到当前配置。[AppActions.ApplyAllSettings](src/FanTemp/src/Core/Actions/AppActions.cs) 刷新应用状态，重新同步草稿中的监控项。风扇配置有变化时由 `FanActions.Apply` 决定启动、停止或拒绝接管。**文件已保存和硬件已接管是两个检查点。**

| 操作 | 行为 |
| --- | --- |
| 首次运行 | 默认停用自动控制，仍可查看支持的通道和测速读数 |
| 普通退出 | 保存设置并尝试交还本次接管的通道。原先已启用的方案保留启用意图 |
| 重新启动 | 原设置已启用时，启动观察器给尚未出现的设备约 20 秒等待时间。当前 Windows 用户、方案、设备和温源的确认信息仍匹配时才尝试恢复 |
| 托盘“停止控制” | 停止输出，清除本机确认信息，并尝试保存停用状态。若保存失败应先排查写入问题 |
| 换电脑、换账号或调整接线 | 重新核对通道和实际接线。物理接线改变可能不会改变传感器标识，软件无法据此判断风扇用途 |

## 5. 风扇控制的三个边界

### 测速和可写通道

`UIController` 创建 `HardwareMonitor`，后者向 `FanRuntime` 传入同一硬件对象与同步锁。`FanRuntime.Discover` 枚举温度输入，并筛选 Super I/O、NVIDIA 和 AMD 硬件上具有有效控制对象和范围的输出。重复标识会被排除。能显示 CPU 温度、风扇转速或泵速，并不代表存在可写通道。独立 USB 水冷控制器需要单独验证和适配。

[FanSpeed.cs](src/FanTemp/src/System/HardwareServices/FanSpeed.cs) 中的 `FanReadings` 在现有硬件锁内每轮读取各测速传感器一次。主面板、横条、任务栏、硬件详情和风扇页共用同一轮整数 RPM，网页读取同轮缓存。风扇页另有定时器负责规则预览与设备状态，转速随监控刷新同步更新。优先保留手选接口，即使停转也不改选。明确标注的接口按用途匹配，只有一个未分配的通用接口在转时可作为 CPU 显示候选。多个通用接口无法区分时由用户指定。

[FanMapper.cs](src/FanTemp/src/System/HardwareServices/FanMapper.cs) 同时构建可选测速接口和监控项绑定。仅在「硬件与系统」可见时随同一轮数据传递接口列表。下拉框使用接口和设备型号保存偏好，同名冲突时加上传感器标识。手选设备离线时保留选择。风扇控制页仍仅展示可控制的接口。

[HardwareMonitor.cs](src/FanTemp/src/System/HardwareMonitor.cs) 打开硬件库时，若已有主板但没有 Super I/O，先重新枚举一次主板组，再建立传感器映射。「重新检测设备」在控制和试转均停止时调用已有的硬件重载流程。普通刷新只采样，不重复打开硬件库。

风扇页在同一硬件内按名称配对。只有同名测速传感器与控制输出各一个时才关联 RPM。显示层按硬件型号分组，保留 `Fan #2` 这样的接口短名。不要根据序号、别名或唯一转动的风扇推断控制对象，也不要用监控页的 [FanMapper.cs](src/FanTemp/src/System/HardwareServices/FanMapper.cs) 替代控制绑定。

对在线接口，实测为零或无法配对时统一显示 `0 RPM` 并隐藏百分比。转速大于零时优先显示硬件报告的百分比，其次显示带“已下发”标记的软件请求值。两者都没有时留空。缺失的温度读数不能按界面的零值处理。

### 规则求值和时间

- `FanSettings` 有标准、静音、性能、游戏四套方案。单个通道支持硬件自动、固定输出和温控曲线。`FanEngine.Evaluate` 只计算决策。阶梯曲线保留回差状态，切换方案或替换配置时应重置，预览与运行时各用独立实例。
- 多个温度源分别计算，取最高有效输出。当前延迟取规则顺序中最后一条给出非自动输出的规则，可能与产生最高百分比的规则不同。调整规则顺序时需要回归这一点。
- `FanDecision.Percent` 为空可能表示正常交还硬件。`MissingInput` 标记输入失效，运行时按故障处理。一个必需温源失效时，不能只用剩余温源继续调速。

| 时间参数 | 作用 | 代码位置 |
| --- | --- | --- |
| `RefreshMs` | 监控界面刷新节奏 | `UIController` |
| 风扇列表定时器 | 每 1000 ms 刷新列表显示 | `FanPage` |
| `Fans.IntervalMs` | 自动控制采样间隔，默认 1000 ms，范围 100～5000 ms | `FanSettings` 和 `FanRuntime.Tick` |
| `FanRule.DelayMs` | 输出改变前等待目标持续稳定，范围 0～9999 ms | `FanEngine` 和 `FanOutputs.Apply` |

`FanRuntime` 使用独立的后台定时器。传感器预热、待执行的输出和临时测试截止时间可能提前唤醒它。界面刷新频率无法用来推算实际写入次数。

### 输出和交还

`FanRuntime.ReadAndControl` 检查当前设备、范围、温源身份与数据新鲜度。`FanRuntimeOutputs.cs` 中的 `FanOutputs` 跟踪实际控制对象和已接管状态，执行限幅、延迟、写入及交还。界面绘制、列表刷新和曲线预览不应直接调用硬件写入接口。

仅采样超时时，运行时暂停整套软件输出并尝试交还已接管通道。保留原方案、启用状态和本次控制授权，通过现有采样循环等待原温源的新样本。温度恢复有效、通道和授权仍匹配时才恢复调速。持续超时只通知一次，手动停止后不自动恢复。

控制通道被占用、关键温源丢失、读数无效、接口变化或写入失败时，运行时停止并尝试交还已接管通道。交还失败需单独告警并阻止自动恢复。进程被强制终止、系统崩溃或驱动失效时，不能保证交还成功。模拟测试无法证明具体硬件能够安全恢复。

## 6. 常见维护任务与排查

| 现象或需求 | 建议检查顺序 |
| --- | --- |
| 设置看似丢失 | 确认实际启动的 EXE 所在目录，检查其 `data/settings.json` 修改时间、目录可写性与备份。重新构建可能在 `dist/` 生成另一个目录。不要先点“全部重置” |
| 重启后自动控制关闭 | 先区分主配置读取失败、风扇结构无效、硬件绑定变化、温源失效及控制冲突。保留原文件，在隔离副本排查。不要用手改启用标志绕过核对 |
| 有 RPM 却不能编辑 | 检查 `FanRuntime.Discover` 是否取得有效控制对象，确认范围与标识是否有效。只有测速信号的设备可以出现在监控页 |
| 有百分比却无对应转速 | 检查 `FanReadings.Collect` 的同设备唯一配对，再检查 `FanPage` 的显示条件。占空比不能换算成实测 RPM |
| 设置保存成功但实际输出未变化 | 先看当前模式和核对页中的目标通道，再检查 `FanRuntime.Snapshot.Waiting`、`FanRuntime.Snapshot.Error`、温源的新鲜度和 `FanDecision`。最后看 `FanOutputs.Apply` 是否仍在等待延迟、目标与上次相同，或已交还硬件 |
| 新增一个设置项 | 修改持久化模型、默认值、草稿复制与合并、页面读写和实际使用点，验证取消、应用、重启。运行期统计字段要检查合并排除项 |
| 增加或调整文案 | 同步 [九种语言资源](src/FanTemp/resources/lang)。缺少译文时会尝试英文回退，测试时还应检查键是否齐全、长文案和窗口缩放 |
| 修改主题或插件 | 区分 [主题文件](src/FanTemp/resources/themes)、[插件模板](src/FanTemp/resources/plugins) 和用户设置中的实例参数。保留上游作者署名，避免把个人配置写回模板 |

**联网功能的已知限制**　[PluginExecutor.cs](src/FanTemp/src/Plugins/PluginExecutor.cs) 与 [NetworkSpeedTester.cs](src/FanTemp/src/Core/NetworkSpeedTester.cs) 仍有直接接受服务器证书的回调。日常本地监控和调速不需要启用这些功能。公开发布前应单独修复并验证无效证书会被拒绝。

## 7. 打包与交付检查

版本统一来自 [src/Directory.Build.props](src/Directory.Build.props)。只需编译或运行模拟测试时可停在第 1 节。准备更新本地发布包时，在项目根目录运行下列命令。

```powershell
./build-portable.ps1
```

- 脚本优先使用 `.tools/dotnet/dotnet.exe`，否则从 PATH 查找 .NET 10 SDK。使用 `-NoRestore` 前应确保主项目已完成对应 `win-x64` 目标的依赖还原，且脚本使用的包缓存可用。
- `./build-portable.ps1 -BuildOnly` 只在 `dist/` 生成轻量便携版目录，省略 `-BuildOnly` 才会生成便携版和源码 ZIP。
- `dist/` 存放解压版。遇到重名目录会给新目录加时间后缀。使用脚本输出的 EXE 路径，避免误开旧目录。
- 版本号由 `src/Directory.Build.props` 维护，采用 `主版本号.次版本号.修订号`。例如 `1.1.0` 对应关于页面 `V1.1.0`、Windows 文件版本和应用清单版本 `1.1.0.0`，发布时使用 Git 标签 `v1.1.0`。发版前同步更新两份 README 中的下载地址和说明文档中的版本号。
- `发布/` 中只保留最新的 `FanTemp-V1.1.0-Portable-win-x64.zip` 和 `FanTemp-V1.1.0-Source.zip`。脚本校验两个包后再成套替换，替换失败会尝试恢复上一套。跨版本打包时，上一版完整发布包会归档到 `.tools/release-history-时间戳/`。打包不会上传 GitHub。
- 便携包的文件清单和源码包的 `$sourceEntries` 分开维护。源码 ZIP 包含本指南、中英文 README 和界面截图。增加新资源类型、项目或文档时，应检查是否需要纳入相应清单。

### 改动后的最小验证

- **配置路径**　在独立可写目录验证首次保存、修改后再次保存、重启读取和备份。只用测试数据模拟损坏主文件，确认恢复时自动控制停用。
- **控制逻辑**　先运行规则与模拟硬件测试。重点检查缺失温源、重复标识、目标变动、延迟、写入失败、停止及恢复失败。实机验证单独记录设备、接口、驱动和交还结果。
- **界面**　运行离屏测试，检查九种语言、窗口缩放、滚动、列表转速归零和恢复、核对页返回及取消。真实系统托盘、不同 DPI 和多显示器仍需实际桌面验证。
- **交付物**　将两个 ZIP 分别解压到独立的空目录，确认便携包只有一个启动入口，双语说明、资源和许可完整，无用户数据。用解压出的源码独立编译和测试，检查是否误依赖了本地参考目录。

修改配置路径、支持范围、控制行为、资源结构或构建方式后，同步修订本指南对应章节。用户操作变化还需更新 [PORTABLE.md](PORTABLE.md)，便携包中的 TXT 由该文件生成。不要直接修改 `dist/` 中的生成文件来修复源码问题。
