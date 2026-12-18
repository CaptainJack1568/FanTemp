<p align="center"><img src="src/FanTemp/resources/assets/app.png" width="64" alt=""></p>
<h1 align="center">FanTemp</h1>
<p align="center"><strong>Windows desktop and taskbar monitoring with custom fan curves</strong></p>
<p align="center"><a href="README.md">简体中文</a>　·　English</p>
<p align="center">
  <strong>V1.0.0 · Windows x64</strong> · <a href="https://github.com/CaptainJack1568/FanTemp/releases/download/v1.0.0/FanTemp-V1.0.0-Portable-win-x64.zip"><strong>Download portable ZIP</strong></a> · <a href="https://github.com/CaptainJack1568/FanTemp/releases/tag/v1.0.0">Release notes</a> ·
  <a href="PORTABLE.md#english">User guide</a>
</p>

Watch CPU and GPU temperatures and fan speeds on your desktop, or keep a few readings in the taskbar. When you want to adjust cooling, use the same settings window to select a temperature source, edit a fan curve and preview its output.

<p align="center">
  <img src="docs/images/panel-en.png" width="30%" alt="Desktop panel showing CPU and GPU usage, temperatures and fan speeds">
  <img src="docs/images/fans-en.png" width="58%" alt="Controllable fan headers grouped by motherboard and graphics card, with RPM and control modes">
</p>
<p align="center"><em>Desktop panel and fan controls. Readings are simulated. Header names and connections are examples.</em></p>

## Get started

1. Check that the [.NET 10 Desktop Runtime for x64](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) is installed. The portable build uses the system runtime.
2. Extract all of `FanTemp-V1.0.0-Portable-win-x64.zip` to a writable folder. Keep `resources` beside `FanTemp.exe` and run the executable. FanTemp requests administrator access and saves settings and history in `data`.
3. Right-click the panel or tray icon and open **Settings → Monitor Items**. Choose separate items for the desktop and taskbar. To see fan speeds or FPS, enable those items and click **Apply**.

**For monitoring alone, leave fan control off.** It starts disabled on a fresh configuration. The **Language** menu offers English, Simplified Chinese, Traditional Chinese, German, Spanish, French, Japanese, Korean and Russian.

## Choose what to monitor

| Reading | Where to set it up |
| --- | --- |
| CPU package, GPU core or hotspot temperature | Choose the device and an available sensor under **System**. CPU speed defaults to the overall reading. CPU voltage prefers VID. |
| CPU fan, case fan or pump speed | Select the RPM sensor under **System**. Changing the displayed source leaves control rules intact. |
| Network traffic, disk activity, RAM and VRAM | Choose and reorder items under **Monitor Items**. Automatic mode totals active physical adapters and physical drives. To follow one device, select it under **System**. |
| Game and desktop FPS | Enable **FPS**. The bundled PresentMon tracks the foreground app first, then the desktop compositor. Insufficient recent frames appear as `--`. |

## Set up a fan curve

Open **Settings → Fan control**, choose Normal, Quiet, Performance or Gaming, then check the device and click **Edit** beside the correct header. Select hardware control, a fixed output or a fan curve.

![Fan curve editor showing temperature on the horizontal axis and requested output on the vertical axis](docs/images/curve-en.png)

The selected point sets **40% at 50°C**. The orange marker shows a preview of **47%** at the sampled temperature. Drag points to reshape the curve. If several temperature sources control one output, the highest request wins. Select **Enable automatic control**, click **Apply** and review the changes. Save one curve as a `.preset` file or back up all four profiles in a `.tfc` file.

> [!WARNING]
> Check connections, minimum stable output and cooling safeguards against your board manual and BIOS. Close other tools controlling the same outputs. Support depends on the hardware and drivers. Some boards require PawnIO. A channel showing `0 RPM` may lack a matching speed sensor. If something goes wrong, choose **Fan control → Stop control** and verify actual speeds. A crash or driver failure can prevent a return to hardware control.

Local monitoring and fan control work with plugins and the web view disabled. Some plugin requests and the network speed test skip HTTPS certificate validation. Avoid these features for now. The optional web view uses HTTP with no password by default. Keep it off the public internet. See the [user guide](PORTABLE.md#english).

## Build from source

Use Windows x64, the .NET 10 SDK and PowerShell 7. Run these commands from the repository root. The first build downloads packages from NuGet.

```powershell
dotnet build FanTemp.slnx -c Release
./build-portable.ps1
```

The `发布/` folder keeps the latest portable and source archives. Run `./build-portable.ps1 -BuildOnly` for just the unpacked app in `dist/`. See the [developer guide in Chinese](DEVELOPMENT.md) for implementation details.

These checks use simulated hardware and offscreen controls. Verify sensor readings, fan control and recovery separately on the target hardware.

```powershell
dotnet run --project tests/FanTemp.FanControl.Tests -c Release
dotnet run --project tests/FanTemp.Runtime.Tests -c Release
dotnet run --project tests/FanTemp.UI.Tests -c Release
```

## License and credits

FanTemp is an independent adaptation of [LiteMonitor](https://github.com/Diorser/LiteMonitor) and [FanCtrl](https://github.com/lich426/FanCtrl). It uses [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) and [PresentMon](https://github.com/GameTechDev/PresentMon). The application icon and tray animation frames come from FanCtrl. FanTemp is released under [GNU GPL v3](LICENSE). See the [third-party notices](THIRD-PARTY-NOTICES.md) for individual licenses and credits.
