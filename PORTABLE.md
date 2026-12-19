# FanTemp V1.1.0

简体中文在前，英文在后。 / The English guide follows the Chinese guide.

## 简体中文

### 1. 首次使用

新配置默认关闭风扇控制。只看温度、转速或帧率时，保持关闭即可。需要调速时，请先读第 4、5 节。

1. 将 Windows x64 便携包完整解压到可写的空文件夹。不要在压缩包内、系统临时目录或只读目录中运行。请保留 `FanTemp.exe` 旁的 `resources` 文件夹，其中包含语言包、主题、插件模板、PresentMon 和许可文件。
2. 轻量便携版需要电脑已安装 .NET Desktop Runtime 10 x64。确认运行环境后双击 `FanTemp.exe`。程序会请求管理员权限，不会自动安装运行时或驱动。
3. 右击监控面板或托盘图标，选择「设置面板」。窗口可拖动边缘调整大小或最大化。首次启动跟随系统显示语言，无法匹配时使用英文。在右键菜单的「语言/Language」可离线切换九种语言，也可在「硬件与系统」选择语言后点「应用」。
4. 在「监控项显示」分别设置「主界面」和「任务栏 / 横条模式」。CPU 和 GPU 的频率、功耗、电压、风扇转速以及实时帧率默认隐藏。如果任务栏列表缺少项目，先取消「仅看显示项」。勾选需要的项目，点「应用」。
5. 在「硬件与系统 → 硬件与传感器设置」选择数据来源。选择来源不会自动勾选监控项，也不会改变风扇控制通道。

「优先使用系统计数器」和「不统计局域网SMB流量」默认均为「启用」。如需关闭其中一项，在对应下拉框选择「不启用」，再点「应用」。

主面板标题旁的风扇图标是静态标识。双行任务栏按每列上下两行中最宽的标题和最宽的数值（含单位）排版，数值靠右对齐。网络上传、下载和磁盘读写至少预留三位数字加单位的宽度。读数更长时扩宽，回落时保持宽度，重建布局时重新计算。其他列仍随内容调整。可在「任务栏设置」中自定义间距。

### 2. 选择硬件与传感器

- **CPU 频率**　默认「自动（整体速度）」。能区分核心组时，可选择性能核、能效核或低功耗能效核，显示该组有效频率的平均值。没有可选分组时，左侧的频率框显示「自动模式」并变灰，使用整体速度。换机后原分组不可用时保留偏好。
- **CPU 电压**　默认「自动（VID 优先）」。先取本轮有效逐核 VID 的最高值，再尝试处理器报告的 VID、VR VOUT、Vcore 和其他可识别的核心电压。VID 表示处理器请求的电压，可能与实测供电不同。手选后只读指定来源，失效时显示 `--`。没有可用来源且未保存手选值时隐藏此项。名称随来源更新，优先使用自定义名称。
- **CPU、GPU、主板和磁盘温度**　下拉列表显示可用测点及最近读数。CPU 自动模式依次尝试封装或 Tctl/Tdie、Tdie、Tctl、最高有效核心温度。GPU 默认显示核心温度。硬件支持时可手选单个核心、热点或显存等测点。更换首选显卡或磁盘会重置对应的温度选择。手选测点失效时显示 `--`。
- **等待测点列表**　硬件忙时，设置页会保留原选择并自动重试。首次加载或切换设备时，可能短暂显示「等待传感器数据」。列表加载成功后仍找不到保存的测点，才显示「未匹配」。
- **温度的用途**　显示选择同步到任务栏和历史记录。高温告警仍按默认测点判断，温控曲线使用各自绑定的温度源。修改面板温度来源后，请单独核对曲线。
- **显卡**　默认优先选择可识别的独显。要看核显，请在「首选显卡」指定型号。各项 GPU 数据来自同一张卡。使用率取该卡各引擎和驱动核心活动率中的最高有效值。独显优先显示专用显存驻留量，Intel 核显优先显示共享显存。
- **磁盘**　自动模式分别合计所有物理盘的读取、写入速度。同一块盘的多个分区只计一次。温度来自一块盘。要查看同一块盘的速度和温度，请指定「首选磁盘」。按需测温通常间隔 30 秒，开启高温告警且默认测点达到阈值时约 5 秒后复查。检测到休眠会跳过读取，部分空闲磁盘会沿用上次读数。温控曲线使用磁盘温度时仍可能访问磁盘。
- **网卡**　下载对应接收，上传对应发送。自动模式汇总 Windows 标为在线的物理网卡，排除回环、过滤接口和虚拟网卡，避免 VPN 流量被计两次。手选只统计指定网卡。今日流量按同一范围累计有效采样之间的字节增量。默认开启「不统计局域网SMB流量」，仅从累计值扣除全机 SMB 估算量。要统计全部收发，请关闭这项。手选网卡时，其他网卡上的 SMB 也可能影响估算。

### 3. 看懂监控读数

- **刷新**　默认每 1000 ms 刷新一次。切换应用、只显示任务栏或隐藏面板不会自动降低设定频率。主界面与任务栏共用读数。风扇控制、磁盘测温和历史汇总各有独立周期。
- **缺少读数**　启动时数据陆续出现。部分频率、使用率和网速需要两次采样，温度和转速要等待设备就绪。主界面显示 `--` 表示暂无有效数据。持续缺失时请检查选中的设备、传感器和驱动。风扇控制列表对缺失转速的处理见第 4 节。
- **频率与负载**　默认启用系统计数器。CPU 使用率优先根据空闲时钟周期计算，缺少可靠计数时会尝试其他读数。整体速度优先使用 Windows 提供的实际频率。GPU 显示当前图形时钟，空闲时可能降频。CPU 和 GPU 默认以 GHz 显示两位小数，在「监控项显示」将单位改成 MHz 可显示整数。
- **硬件参数校准**　在「硬件与系统」中查看进度条上限。「自动」表示读取到了匹配的硬件或驱动参数，「默认」表示使用软件预设值。直接修改任一数值并应用后，该项显示「手动」。清空输入框或点击 ↺ 可恢复自动识别，无法识别时使用默认值。校准只影响显示，不改变硬件功耗限制、风扇控制或告警阈值。
- **功耗和电压**　独显功耗优先取板卡或封装读数，AMD 核显及类型不明的 AMD 显卡只取可信的图形核心功耗。能唯一匹配 NVIDIA 显卡但缺少直接读数时，尝试取驱动最近一秒有效总功耗样本的平均值。GPU 电压取决于硬件和驱动支持。电池充电为正，放电为负。
- **单位**　温度和百分比按整数显示。内存用量以 GB 显示一位小数。网速和磁盘读写速率以 KB/s、MB/s、GB/s 显示时分别保留零位、一位、两位小数，任务栏默认省略 /s。
- **实时帧率**　启用后请等待数秒。随包的 PresentMon 统计前台游戏或应用最近一秒的提交帧率。打开 FanTemp 设置时，原应用仍在渲染就可继续跟踪。没有可用的前台帧时使用桌面合成帧率。静止画面、样本不足或采集失败时可能显示 `--`。无需另装 RTSS。
- **已开机**　按整分钟显示，包含睡眠和休眠。重启或关机后快速启动会重新计时。锁屏、切换用户或重开软件不会重置。启动校准时可能短暂显示 `--`。若 Windows 系统日志不可读或缺少启动记录，改用内核累计时间，快速启动后可能包含上一次运行的时长。

### 4. 辨认风扇和水泵

- **选择测速接口**　在「硬件与系统」中，对照接口名、转速和设备型号，为 CPU 风扇、CPU 水泵或机箱风扇选择测速接口，然后点「应用」。在「监控项显示」中勾选需要显示的转速。自动模式无法识别机箱风扇时，面板显示 `--`。选中接口明确报告零转速时显示 0 RPM。
- **查看可调接口**　右击面板或托盘图标，选择「风扇控制 → 设置」。列表按设备型号分组，只列可调接口。CPU 风扇、机箱风扇和水泵通常归在主板下。纯测速和温度传感器不会单独列出。
- **核对转速**　主界面、任务栏、硬件详情和风扇控制共用测速数据。控制页按同一设备上唯一同名的控制与测速接口配对。实测为零或无法匹配读数都会显示 0 RPM，百分比留空。仅凭 0 RPM 无法判断是否停转。转速大于零时优先显示硬件报告的控制百分比，包括 0%。只有软件请求值时标明「已下发」，两者都没有时留空。
- **确认接线**　即使主板只有一个接口持续报出转速，测速编号和控制编号也可能不同。对照主板标识与 BIOS 中的 CPU_FAN、CHA_FAN 或 SYS_FAN 确认。可在「编辑」中为当前模式命名，名称不改变接线或绑定。
- **接口缺失**　先停止控制并结束测试，再点「重新检测设备」。离线通道可在「未匹配的规则」中重新绑定。部分主板 Super I/O、NVIDIA 和 AMD 接口可通过 LibreHardwareMonitor 控制，部分设备需要 PawnIO 或厂商驱动。能读取转速不一定能调速。独立 USB 水冷和外接控制器没有专用支持。

### 5. 设置、测试与停止调速

**调速前**　关闭可能控制同一接口的 FanCtrl、FanControl 或厂商工具。核对接线、允许输出范围、最低稳定转速和温度限制。保留固件散热保护。不要用未知接口或水泵试转。

1. 选择标准、静音、性能或游戏模式，点接口旁的「编辑」。可以交给硬件自动控制、设置固定输出或添加温控曲线。要启用自动控制，当前模式至少需要一个固定输出或曲线通道。固定值和所有曲线节点都要在接口允许范围内。
2. 为每条曲线选择温度源。拖动节点，或用左右键选点、上下键调输出。温度按最接近的整数 °C 查曲线，超过 100°C 按 100°C 计算。阶梯模式可设置降温回差。同一接口取各条曲线中最高的请求值，全部交还硬件时使用硬件自动。通道预览显示合并结果，橙色标记对应选中曲线的温度。
3. 「采样间隔」决定自动控制通常多久检查温度并计算输出，范围 100–5000 ms，默认 1000 ms。「调速延时」要求目标值保持稳定一段时间，目标变化会重新计时。
4. 在设置页编辑只改草稿。「固定输出」中的「临时测试」会在单独确认后立即尝试调速，约 5 秒后尝试恢复原方案，可点「结束测试」提前停止。测试前务必确认接口。
5. 勾选「启用自动控制」，点「应用」或「确定」，核对每个接口和控制规则。点「启用控制」或「应用更改」确认，点「返回修改」或按 Esc 继续编辑。运行中修改风扇方案也需要确认。直接从托盘选择模式会请求启用该模式，确认并保存后生效。
6. 要停止并保持停用，选择「风扇控制 → 停止控制」，确认硬件已恢复。正常退出会尝试交还控制权。若保存的设置仍启用自动控制，下次启动会在用户、接口和来源校验通过后尝试恢复。「硬件与系统 → 托盘图标动画」默认开启。停止控制时图标暂停旋转。动画速度与 RPM 无关。

**等待温度**　即使面板仍显示温度，温控曲线也可能暂时收不到新样本。采样超时时，FanTemp 会暂停整套软件调速并尝试交还硬件，保留自动控制开关和原方案。超时持续时只提醒一次。原温度源恢复有效采样、设备和原方案的控制权限核验通过后，调速会自动继续，无需重新开启。主动停止后不会自动继续。

**控制已停止**　温度源丢失、读数无效、接口变更、控制冲突或写入失败时，FanTemp 会停止整套软件控制并尝试交还硬件。排除故障后需手动启用。

收到暂停、停控或交还失败的提示时，请立即检查实际温度、转速及硬件控制状态。当前版本仍需实机验证，强制终止、崩溃或驱动故障后无法保证恢复。

托盘通知和「风扇控制」页会显示原因。提示中的箭头从温度源指向关联的风扇接口。可按时间在 `data/FanTemp_Error.log` 中核对故障记录，排查时只分享相关行并遮盖设备信息。

### 6. 备份、恢复与迁移

- **单条曲线**　「温控曲线 · 预览」可离线编辑并保存 `.preset`，不会调速。文件包含曲线和相关参数，不含设备绑定。载入预设时保留当前规则的温度源。
- **四个模式**　「备份方案」将当前草稿导出为 `.tfc`，保存位置自行选择，不包含允许接管风扇的本机确认信息。「载入方案」会替换草稿中的四个模式、采样间隔和温度源名称，并关闭草稿里的自动控制。正在运行的方案会继续执行，直到你应用更改或停止控制。
- **全部设置**　`data` 在首次写入时创建。`data/settings.json` 保存设置，硬件和流量历史另存。主配置无法读取时，程序会尝试同目录下的 `settings.json.bak`，再失败则使用默认设置。这两种情况下自动控制均关闭。配置可能包含访问密码，请勿公开分享。
- **更换目录或电脑**　先停止控制。如已启用「开机启动」，移动前先关闭。正常退出后备份整个 `data` 和 `resources` 下自定义的主题、插件。新目录不会自动导入旧数据。要沿用设置，先在程序退出时将备份的 `data` 放到新目录的 `FanTemp.exe` 旁。确认接线、设备和所有模式后再启用调速，按需重新开启「开机启动」。

### 7. 联网与系统工具

本地监控和风扇控制无需开启插件或网页版。新配置默认关闭这两项。请只使用可信来源的程序和插件。

- 内置插件保留模板作者 LiteMonitor 的署名。天气、行情等插件启用后可能访问外部服务。打开「网速测试」会下载和上传测试数据。插件请求和网速测试中存在跳过 HTTPS 证书校验的代码，建议暂不使用这些联网功能。
- 「主界面设置 → 网页版显示」使用 HTTP，启用后会监听各网络接口。访问密码默认为空，能连到服务的设备可直接查看数据。如需使用，请设置独立密码，仅在可信网络内开放，避免暴露到互联网。
- 「清理C盘临时文件」会尝试删除当前用户临时目录中的文件和子目录。「重启资源管理器」会影响桌面会话。监控和调速都不需要执行这两项操作。

## English

### 1. Getting started

Fan control is off in a new configuration. Leave it off if you only want to monitor temperatures, fan speeds or FPS. Read sections 4 and 5 before adjusting fan speeds.

1. Extract the entire Windows x64 archive to an empty, writable folder outside the system temp folder. Keep `resources` beside `FanTemp.exe` for language packs, themes, plugin templates, PresentMon and licenses. Do not run the app from inside the ZIP or from a read-only folder.
2. The portable build requires .NET Desktop Runtime 10 x64 on your PC. Once the runtime is installed, double-click `FanTemp.exe`. The app requests administrator privileges. It does not automatically install the runtime or drivers.
3. Right-click the panel or tray icon and choose **Settings**. You can resize or maximize the window. FanTemp starts in your Windows display language when supported, otherwise in English. Choose **Language** in the right-click menu to switch between nine offline languages, or select a language under **System** and click **Apply**.
4. In **Monitor Items**, choose what to show separately for **Panel** and **Taskbar / Bar**. CPU and GPU clocks, power, voltages, fan speeds and FPS are hidden by default. If items are missing from the taskbar list, clear **Enabled Only**. Select the items you want and click **Apply**.
5. Choose your devices and sensors under **Settings → System → Source**. Choosing a source leaves the visibility of the item and the fan control bindings unchanged.

**Use Sys Counters** and **Ignore SMB Traffic** both default to **Enable**. To turn either one off, select **Disable** from its drop-down list and click **Apply**.

The fan icon beside the panel title is static. In the two-row taskbar, each column fits its widest label and its widest value including the unit. Values align to the right. Network and disk rates reserve room for three digits plus the unit. A wider reading expands that space until the layout is rebuilt. Other columns still resize with their content. To adjust spacing, open **Settings → Taskbar**.

### 2. Choosing devices and sensors

- **CPU Clock** — The default is **Auto (overall speed)**. Where available, choose performance, efficiency or low-power efficiency cores to see the average of valid readings for that group. Without selectable groups, the clock selector stays on the left and shows a disabled automatic setting. The panel uses overall speed and keeps your preference for other PCs.
- **CPU Volt** — **Auto (VID first)** uses the highest valid per-core VID in the current sample. It then tries processor-wide VID, VR VOUT, Vcore and other recognized core voltage readings, in that order. VID is the voltage requested by the processor and can differ from the measured supply voltage. A manual selection shows `--` if that source is unavailable. The selector is hidden if there are no sources and no saved manual choice. The label follows the source unless you set a custom name.
- **CPU, GPU, motherboard and drive temperatures** — The lists show available sensors and their latest readings. Automatic CPU selection tries package or Tctl/Tdie, then Tdie, Tctl and the hottest valid core. The GPU defaults to core temperature. Individual cores, hot spots and memory sensors are selectable where available. Changing the preferred GPU or drive resets its temperature selection to automatic. A missing manual sensor shows `--`.
- **Waiting for sensors.** When hardware is busy, the settings page keeps your selection and retries automatically. The list may briefly show a waiting message when you first open the page or switch devices. A saved sensor is marked as missing only after a successful scan.
- **Temperature sources.** The panel, taskbar and history share the display selection. Thermal alerts keep their default sensors. Each fan curve uses its own source. Check it separately when changing the displayed temperature.
- **GPU** — Automatic selection prefers a recognized discrete GPU. To monitor integrated graphics, select that adapter under **GPU**. GPU metrics use one adapter. Load uses the highest valid engine or driver core activity on that adapter. Discrete GPUs prefer resident dedicated memory, while integrated Intel GPUs prefer shared memory.
- **Disk** — Automatic mode totals reads and writes separately across physical drives. Multiple partitions on a drive count once. Temperature comes from one drive. Select a specific drive to see its speed and temperature together. Temperature is normally checked every 30 seconds on demand. If alerts are enabled and the default sensor reaches the threshold, FanTemp checks again after about 5 seconds. It skips drives detected as asleep and can reuse readings for idle drives. Fan curves tied to drive temperature can still cause disk activity.
- **Network** — Download is received traffic and upload is sent traffic. Automatic mode totals the physical adapters Windows reports as online. It excludes loopback, filter and virtual interfaces to avoid counting VPN traffic twice. A manual selection tracks just that adapter. Daily totals use byte differences between valid samples from the same sources. **Ignore SMB Traffic** subtracts estimated system-wide SMB traffic from the totals only. Turn it off to count all traffic. With one adapter selected, SMB activity on other adapters can affect this estimate.

### 3. Understanding the readings

- **Rate** — The default interval is 1000 ms. Switching apps, showing only the taskbar or hiding the panel keeps the selected interval. The panel and taskbar share readings. Fan control, drive temperature checks and history aggregation have separate intervals.
- **Missing values** — Readings appear as devices become ready. Some clocks, usage figures and network speeds need two samples. The panel shows `--` while a reading is unavailable. If this persists, check the selected device, sensor and driver. Section 4 explains how the fan control list handles missing RPM.
- **Clocks and load** — System counters are on by default. CPU usage prefers idle cycle counts and falls back to other readings when needed. Overall CPU speed prefers the current frequency reported by Windows. GPU clock shows the current graphics frequency, which can drop at idle. Both clocks default to two decimal places in GHz. Set the unit to MHz in **Monitor Items** for whole numbers.
- **Calibration** — In **System**, each bar shows its upper limit and source. **Auto** uses a matching hardware or driver value. **Default** uses a preset. Edit any value and apply to keep a **Manual** limit. Clear the field or click ↺ to restore automatic detection, with a preset if detection fails. Calibration affects only the display and leaves hardware power limits, fan control and alert thresholds unchanged.
- **Power and voltage** — Discrete GPUs prefer board or package power. Integrated or unclassified AMD GPUs use only trusted graphics core power readings. For a uniquely matched NVIDIA GPU without a direct reading, FanTemp tries to average valid total power samples from the last second. GPU voltage depends on hardware and driver support. Battery charging is positive and discharging is negative.
- **Units** — Temperatures and percentages display as whole numbers. Used RAM displays in GB with one decimal place. Network and disk rates use whole KB/s, one decimal place for MB/s and two for GB/s. The taskbar omits /s by default.
- **FPS** — Allow a few seconds after enabling it. The bundled PresentMon measures frame submissions by the foreground game or app over the last second. When you open FanTemp settings, it can continue tracking the previous app while it renders. If no foreground frames are available, FanTemp uses desktop compositor frames. A static desktop, too few samples or a failed capture can produce `--`. No separate RTSS installation is needed.
- **Uptime** — Counts whole minutes since power-on, including sleep and hibernation. A restart or Fast Startup begins a new count. Locking the screen, switching users and reopening FanTemp keep the count. The panel may briefly show `--` at startup. If the Windows System log has no accessible boot record, FanTemp uses kernel uptime, which may include earlier sessions after Fast Startup.

### 4. Identifying fans and pumps

- **Choose a speed sensor.** Under **System**, check the header, RPM and device model, select a sensor for the CPU fan, pump or case fan, then click **Apply**. Under **Monitor Items**, choose which speeds to display. If automatic mode cannot identify a case fan, the panel shows `--`. A sensor reporting zero shows 0 RPM.
- **Find adjustable outputs.** Right-click the panel or tray icon and choose **Fan control → Settings**. The list groups controllable outputs by device model. CPU fans, case fans and pumps usually appear under the motherboard. Read-only speed and temperature sensors have no separate control rows.
- **Read the columns.** The panel, taskbar, hardware details and fan control share speed samples. The control list pairs a unique output and a unique same-name speed sensor on the same device. Both a measured zero and a missing match display as 0 RPM with a blank percentage. This alone cannot confirm a stopped fan. Above zero RPM, hardware-reported duty takes priority, including a reported 0%. A software request alone is marked **Commanded**. The percentage stays blank when neither is available.
- **Check the wiring.** Speed sensor and control numbers can differ even when only one motherboard sensor shows a steady positive speed. Check the board and BIOS labels, such as CPU_FAN, CHA_FAN or SYS_FAN. Under **Edit**, a name applies to the current profile and leaves the control binding intact.
- **Missing outputs.** Stop control and end any test before choosing **Rescan devices**. Rebind offline channels under **Unmatched rules**. LibreHardwareMonitor supports some motherboard Super I/O, NVIDIA and AMD outputs. Some devices require PawnIO or vendor drivers. A speed reading alone does not establish control support. There is no dedicated support for USB liquid coolers or external controllers.

### 5. Setting, testing and stopping fan control

**Before adjusting speeds**, close FanCtrl, FanControl and any vendor tools controlling the same outputs. Verify the wiring, allowed output range, minimum stable speed and temperature limits. Keep firmware cooling protection enabled. Never test an unidentified output or a pump.

1. Choose Normal, Quiet, Performance or Gaming and click **Edit** for a channel. Choose **Hardware**, **Fixed output** or **Fan curve**. To enable automatic control, the active profile needs at least one fixed or curve channel. Fixed values and all curve points must fall within the channel's limits.
2. Choose a temperature source for each curve. Drag points or use Left and Right to select a point and Up and Down to adjust it. Curves use the nearest whole degree Celsius, capped at 100°C. Stepped curves support hysteresis on cooling. The highest requested percentage wins for each channel. If all rules yield to hardware, hardware control takes over. The channel preview shows the combined result. The orange marker tracks the selected curve's temperature.
3. **Sample interval** sets how often automatic control normally checks temperatures and calculates outputs. The range is 100–5000 ms and the default is 1000 ms. A configured delay waits for a stable target and restarts when the target changes.
4. Settings edits stay in the draft. **Test** under **Fixed output** requests a speed change immediately after separate confirmation. After about 5 seconds, FanTemp tries to restore the previous plan. Click **End test** to stop early. Verify the channel before testing.
5. Select **Enable automatic control**, then **Apply** or **OK**. Review each connector and its rule. Choose **Enable control** or **Apply changes** to confirm. **Back to editing** or Esc returns to the draft. Changing a running plan also requires confirmation. Selecting a profile directly from the tray requests activation after review and a successful save.
6. To stop control and keep it off, choose **Fan control → Stop control** and verify recovery. A normal exit attempts to release the outputs. If automatic control remains enabled in the saved settings, the next launch tries to resume it after checking the user, outputs and sources. **Settings → System → Tray animation** is on by default. The icon pauses when control stops. Its speed is independent of RPM.

**Waiting for temperature** — A curve may stop receiving fresh samples while the panel still shows a temperature. If sampling times out, FanTemp pauses the entire plan and tries to return control to hardware. It keeps your plan and automatic control setting. You get one notification if the timeout persists. Control resumes automatically after the original sources provide fresh, valid readings and the device and permission checks pass. Stopping control yourself prevents automatic resumption.

**Control stopped** — A missing sensor, invalid reading, changed fan channel, control conflict or failed write stops the entire plan. FanTemp tries to return control to hardware. Resolve the issue before enabling control again manually.

If FanTemp reports a pause, a stop or a failure to restore hardware control, immediately check temperatures, actual fan speeds and hardware control status. This build still needs testing on real hardware. Recovery after a forced exit, crash or driver failure is not guaranteed.

The tray notification and the **Fan control** page show the reason. An arrow points from the temperature source to the associated fan channel. Look up the incident by time in `data/FanTemp_Error.log`. Share only the relevant lines and redact device details.

### 6. Backups, recovery and moving the app

- **One curve.** Use **Fan curve · Preview** to edit and save a `.preset` offline without adjusting any fans. It contains the curve and its parameters without device bindings. Loading a preset preserves the current rule's temperature source.
- **All four profiles.** **Back up** exports the current draft to a `.tfc` file at a location you choose. The backup excludes permission to take control. **Load plan** replaces all four profiles, the sample interval and temperature source names in the draft and turns off automatic control there. A running plan continues until you apply changes or stop it.
- **All settings.** FanTemp creates `data` on first write. Settings are stored in `data/settings.json`. Hardware and traffic histories are separate. If the settings file cannot be read, FanTemp tries `settings.json.bak`, then defaults. Automatic control stays off in either recovery case. Settings can contain access passwords. Keep them private.
- **Moving to another folder or PC.** Stop control first. If **Auto Start** is enabled, turn it off before moving. Exit normally and back up the entire `data` folder and any custom themes or plugins under `resources`. A new folder does not import old data automatically. To reuse your settings, place the backed-up `data` folder beside the new `FanTemp.exe` while the app is closed. Check the wiring, devices and every profile before enabling fan control. Re-enable **Auto Start** if needed.

### 7. Network features and system tools

Local monitoring and fan control work with plugins and the web view off. Both are off in a new configuration. Use only trusted programs and plugins.

- Bundled templates retain their LiteMonitor author credits. Enabled weather and market plugins can contact external services. Opening **Network Test** downloads and uploads test data. Plugin requests and Network Test include code that bypasses HTTPS certificate validation. Avoid these network features for now.
- **Main Panel → Web Display** uses HTTP and listens on all network interfaces when enabled. With the default empty password, any device that can reach the service can view the data. If you need this feature, set a separate password and limit access to a trusted network. Keep the service off the public internet.
- **Clean Temp Files** tries to delete files and subfolders in the current user's temporary directory. **Restart Explorer** affects the desktop session. Monitoring and fan control do not require either action.
