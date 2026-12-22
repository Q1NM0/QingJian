# 轻检 3.4.5

这套 C# 源码可构建便携程序及当前账户安装版。目标为 Windows 10 或 11 桌面环境，.NET Framework 4.8 或 4.8.1。WPF 界面、图标与使用说明嵌入主程序，无需第三方包。编译、清理扫描和本机设备清单可离线运行。联网检查和安装驱动使用系统配置的 Windows 更新源，受本机策略和更新服务可用性限制。

## 编译

在 Windows 上打开 PowerShell 7，进入仓库根目录后运行下列命令。

```powershell
.\build.ps1
```

脚本调用 Windows 自带的 .NET Framework C# 编译器，输出 build\QingJian.exe。启动该文件即可。构建使用 AnyCPU 和 asInvoker 清单，编译和普通启动无需管理员权限。驱动安装要求管理员权限。普通权限下，用户点击“管理员复核”并确认后，程序通过 Windows 的 runas 请求授权，另开驱动复核窗口。

如需构建安装版，使用下列命令。脚本先生成主程序，再将主程序嵌入安装程序。

~~~powershell
.\build.ps1 -Setup
~~~

分发便携版时，将主程序复制为“轻检.exe”，和“使用说明.txt”一起压缩即可。请勿打包本机报告、备份、测试输出或签名私钥。3.4.5 版使用自签名证书，Windows 默认不信任该证书。源代码重建不附带原始私钥，生成文件的校验值也会变化。分发前请自行核对签名与 SHA-256，通过可信渠道提供校验值。

## 安装和数据目录

- 首次安装可选本机固定盘上的父目录，安装助手追加 QingJian。如果所选文件夹已名为 QingJian，直接使用该目录。选盘符根目录时使用该盘的 Programs\QingJian。便携版直接解压。已安装的版本原位更新，更换安装路径前请先停用定时体检并关闭程序，运行与当前安装相同版本的原始安装包，点“迁移位置”，完成后可重新启用定时体检。
- 安装版、便携版和定时体检共用当前账户的数据位置。默认目录为 %LOCALAPPDATA%\QingJian，自定义位置记录在 HKCU\Software\QingJian 的 DataDirectory 值中。请通过“设置与更新”→“数据存储位置”更换目录。
- 切换前关闭其他轻检实例。选择本机固定盘上独立于程序目录的新建或空的专用目录，DataLocation.cs 复制并校验成功后立即切换。原目录留作备份。程序、各盘隔离文件、临时更新包和单独管理的发布密钥不随之迁移。自定义位置不可用时，交互启动可选择切回默认目录，记录不会自动合并。

## 结构

- App.cs、Main.xaml、Dialogs.cs、Cleanup.cs 提供界面、异步作业、筛选与确认流程。
- Model.cs 管理扫描范围和结果。FileScanner.cs、AppCacheScanner.cs 与 FolderScanner.cs 分别处理常规文件、应用缓存和手动指定的文件夹。
- DiskCatalog.cs 识别直接挂载、已就绪的本地固定卷并去重。DrivePanel.cs 负责选盘和按盘筛选。DriveJunkScanner.cs 只检查盘根 Temp、Tmp 里命名规则严格的旧文件，复核通过后可手动回收。FolderScanner.cs 也负责各盘只读文件分析和跨盘比对。
- EmptyKeyScanner.cs 与 LeftoverScanner.cs 只读检测注册表项，复核时再次判断。RegistryGuard.cs 在事务中读取单个叶子键、备份原始值、校验文件并删除。同一进程可使用内存快照还原，不覆盖同名键。Recycle.cs 将复核后的文件移入隔离区或按用户选择交给 Windows 回收。
- Report.cs 生成无脚本的 HTML 报告，报告和备份不随软件分发。

## 总览、文件与系统维护

- Overview.cs 负责总览、磁盘余量、深浅色切换、系统修复工具和体检摘要。日常体检按当前用户权限执行，保留最近 30 条摘要。定时体检由使用者手动启用，登录期间每天只检查，不执行清理或驱动更新。
- 从 2.2 起，轻检默认在每次正常启动时后台读取固定站的签名清单。只有签名有效且版本高于本机时，才弹窗提供“一键更新”和“稍后再说”。启动检查不会下载或安装更新包，联网和验证失败时不弹窗。定时体检和驱动管理员复核跳过这项检查。
- 在“设置与更新”中可关闭“启动时检查更新”，仍可在“总览”手动检查。ReleaseFeed.cs、FeedSignature.cs 和 OneClickUpdate.cs 处理版本查询、验证和更新。2.1 及以上版本可从总览手动检查并一键升级，2.0 及更早版本需先从下载页手动升级。
- SafeStore.cs 保存当前账户设置、保护名单、操作记录和同盘隔离信息。文件默认移入隔离区，普通垃圾清理可改选 Windows 回收站。隔离前记录还原信息，使用当前账户的 DPAPI 保护元数据。隔离文件本体没有额外加密。恢复和永久清理前重新核验内容，恢复遇同名文件会停止。历史大小按逻辑字节统计。
- StorageScan.cs、StorageFiles.cs 和 StoragePages.cs 提供空间分组、指定保留副本的重复文件处理、跨盘搬迁、聊天与游戏文件及失效快捷方式专项检查。搬迁先复制并核对文件正文的 SHA-256，再隔离原件。普通扫描中的个人文件仍仅供核对。
- UpgradeApps.cs 读取桌面应用登记，交给 Windows 应用列表执行卸载，返回后复核登记、相关路径和候选目录。不会直接运行登记中的卸载命令。
- HardwareInventory.cs 读取本地 WMI、DXGI 显卡显存和显示输出，支持导出离线配置报告。HardwareDiagnostics.cs 采样 CPU、物理内存、图形引擎和进程，按事件 ID 汇总启动速度和运行异常。HardwarePages.cs 负责四个工具窗口。传感器和事件记录依赖设备、驱动及访问权限，缺少信息时显示未取得。

## 驱动检查与安装

- DriverCenter.cs 管理独立的驱动界面、取消请求、筛选与记录。DriverInventory.cs 通过本机 WMI 读取 Win32_PnPEntity 和 Win32_PnPSignedDriver，合并设备状态和驱动版本。DriverReport.cs 生成独立的离线 HTML 报告，不单列硬件 ID 或设备实例 ID。
- DriverSearch.cs 通过 Windows Update Agent 查询系统默认更新源，包含常规与可选驱动。用户首次进入驱动页只读取本机清单，点击“联网检查更新”才会查询更新源。没有候选包不能证明厂商没有发布更新版本。
- DriverPolicy.cs 将候选包与本机硬件 ID、设备状态、驱动版本和日期比对。部分版本号取自更新标题，无法比较版本号时可能使用日期。仅兼容 ID 匹配、疑似固件、可能回退等项目仅供核对。本机设备清单或更新源查询结果不完整时禁止安装。
- DriverReview.cs 处理权限、许可与逐项核对。命令行参数 --driver-review 仅传递更新标识和修订号供再次查询后预选。复核窗口必须由用户发起联网检查，再确认完整清单和许可条款。确认后程序重新查询更新源和本机清单，拒绝重复、指向同一设备或复核时发生变化的候选包。
- DriverInstaller.cs 通过 Windows Update Agent 下载并安装已确认的单个驱动，不强制安装，不主动重启。DriverBatch 对所选更新逐项处理，遇到失败、重启要求或用户请求停止时不再处理后续项目。驱动安装不使用清理模块的注册表备份，也不会自动创建系统还原点。
- UpgradeTools.cs 和 UpgradeInfo.cs 提供驱动分类与建议、厂商官方渠道、还原点状态及最近 100 条轻检驱动操作历史。检查还原点不能保证可成功恢复，请按需在 Windows 中创建并核实。
- UpgradeBackup.cs 通过 Windows PnPUtil 导出第三方包并生成 SHA-256 清单。恢复前校验选中的 INF 及其配套文件，确认后请求管理员权限，由 Windows 判断实际适用设备及版本。恢复仅使用本机可信备份，校验清单本身不提供来源认证。

## 制作更新包

日常构建使用 build.ps1。公开版本保留上游更新地址与验证公钥。若要独立分发修改版，应使用自己的更新地址、发布密钥和程序标识，避免和原版混用。仓库不包含原发布者的私钥。以下步骤仅适用于持有原发布密钥的维护者。先同步 src/App.cs 与 setup/Setup.cs 的程序集版本号，并更新 app.manifest、界面文字与指南。用 PowerShell 7 运行以下命令生成本地发布目录。

~~~powershell
.\publish.ps1 -SignFeed
~~~

上述命令仅签署更新清单。清单签名私钥由当前用户的 DPAPI 保护，默认位于 %LOCALAPPDATA%\QingJianPublisher。若维护者另行指定了密钥目录，发布脚本使用 HKCU\Software\QingJian 下的 PublisherDirectory 值。密钥目录与 DataDirectory 独立，应放在项目和分发目录之外。不要重新初始化、替换或公开私钥。失去原私钥后已分发客户端不能验证新密钥签发的清单，需要通过可信渠道重新分发包含新公钥的程序。省略 -SignFeed 可以本地构建，但不能发布到现有一键更新渠道。

## 3.4.5 轻量工具

- 默认开启。使用轻量首页时，浏览“全部工具”目录、按 Ctrl+K 搜索、查看磁盘空间、空间趋势和清理记录均无需加载完整 WPF 界面。启动更新检查沿用原设置。
- 复杂功能仍加载完整界面，内存占用可能超过 60 MB。核对轻量工具间切换以及进入完整界面后返回首页的行为，保留 3.4.4 的释放条件和保护规则。
- 在“显示与性能”取消勾选“轻量工具”，保存后重开。确认轻量首页仍可使用，进入工具时按原方式加载完整界面。

## 3.4.4 返回轻量首页后释放内存

- 默认开启。从轻量首页进入完整界面，返回首页并在前台静置 4 秒后，轻检用同一 EXE 启动新的轻量窗口。确认新窗口就绪后原进程退出。交接期间两个进程短暂共存，新窗口跳过本次启动更新检查。
- 有未完成任务、弹窗、仅限本次的撤销操作、非默认扫描选择、驱动诊断记录或待重启提示时保留原窗口。主动提醒和托盘模式等仍使用完整界面。
- 再次进入工具时需重新加载完整界面。可在“显示与性能”取消勾选“返回轻量首页后释放内存”。检查关闭该选项后的返回行为，并分别记录交接期间两个进程的合计工作集和原进程退出后的空闲工作集。

## 3.4.3 的轻量首页（历史版本）

- 默认在同一进程先显示轻量首页，首次进入具体功能时再加载完整 WPF 界面。首次切换可能短暂等待，返回首页后仍保留完整界面，关闭窗口时退出。
- 在“显示与性能”中取消勾选“轻量首页”，保存并重开后可直接进入完整首页。主动提醒、最小化到托盘、自定义常用工具、系统默认绘制、安全启动等场景沿用完整界面。
- 用 LightHomeTests 核对首页选择与切换。分别检查深浅色、评分、四个常用入口、Ctrl+K、磁盘提醒、启动更新和退出。比较内存时固定窗口尺寸、缩放和体检历史，分别记录启动联网检查完成后的空闲工作集，以及加载完整界面并返回后的工作集。

## 3.4.2 的界面绘制

- 首页和全部工具只复用当前快捷入口与上次打开的分组。切换时将同名命令指向可见按钮。调整主题、排序或收藏后重新生成，最近使用单独刷新。用 ToolLibraryTests 检查切换前后控件、记录和动画。
- 创建主窗口之前为当前进程选择 WPF SoftwareOnly，省去整页透明度动画。评分环、操作反馈和原有低配置判断独立保留。无内存轮询或强制回收。
- 在“显示与性能”取消勾选“省内存绘制”后，下一次启动使用 WPF Default。绘制偏好单独存放，兼容旧显示设置。安全启动临时忽略此偏好。大窗口连续调整尺寸时，软件绘制可能增加 CPU 开销。
- 运行 RenderingTests、ContrastTests、StartupUpdateTests 和 ExitTests，检查两种绘制路径、保存与取消、安全启动、明暗主题、更新检查和退出。对照工作集时固定窗口尺寸、缩放和历史记录，把联网验签后的测量与单测首页分开记录。

## 3.4.1 的启动与内存

- build.ps1 使用系统 .NET Framework 4.x 自带的 MSBuild 和 PresentationBuildTasks，将主题标记和 WPF 布局预编译为 BAML。界面、名称表和原始 Main.xaml 均嵌入 EXE。无需单独安装 Visual Studio 或随程序分发生成文件。普通构建重新生成布局，测试构建按标记和脚本摘要复用。修改根页面的名称或缩进后应同步检查模板提取逻辑。
- DeferredViews 负责首次访问时创建工具、扫描范围、体检、结果、驱动和进度界面。首次绘制之后再异步取磁盘数据，按需加载托盘与图标。空闲时无性能轮询。关闭窗口会停用计时器，最小化不打断正在处理的任务。
- 体检和清理先显示摘要，按需绑定结果列表。离开明细时保留原选择，离开驱动页时清理候选与清单，再次进入重新读取。加密扫描索引保存固定长度指纹，旧索引首次重建。取消后释放临时索引。同类扫描使用上次完整记录和当前速度，数据不足时不显示预计剩余时间。
- 窗口尺寸及位置保存在当前数据目录。安全启动跳过窗口记忆。低配置电脑减少动画、降低刷新频率并限制比对并发。运行性能为从程序入口到首次绘制的耗时和打开设置时的一次内存快照。
- 用 LeanTests、LeanScanTests、LazyResultsTests、WindowSessionTests 和 ExitTests 检查首次加载、索引、估时、明细、窗口恢复和退出。性能对照应交错运行相同负载，预热后分别比较首屏、空闲工作集和打开工具后的工作集。不强制回收内存。

## 3.4.0 的规则与诊断

- 清理预演根据已核实的低风险文件生成勾选方案。空间估算不计作实际释放量。来源排行、应用关联、快照与恢复检查分别由 CleanupPlanTests、AppLinksTests、AppReviewTests、RecoveryAuditTests 覆盖。
- CachePolicy 从固定下载页读取带独立签名的规则版本和应用标识。仅开放内置的缓存模板，禁止远端指定路径、脚本和自动勾选条件。用 RulePackTests 传入下载页的本地路径验签，用 --live 核对线上版本。
- 增量索引只复用未达到清理条件且元数据未变的部分文件判断。四次复用或七天后重新核实，候选和注册表每次检查。可手动强制完整检查。自动整理默认关闭，开启后每天至多在一次完整手动体检结束时处理过期索引和可验证的旧更新文件，保留每类最近两个旧版本。
- HealthTrendTests、FailureReviewTests、BootReviewTests、EnduranceTests 和 HealthCoverageTests 覆盖历史趋势、事件关联、启动性能、存储遥测及跳过项复核。系统记录或权限不足时保留未知状态。DriverSourceTests 默认使用本地样本，传 --catalog 才联网查询部分显卡公版，不做安装。
- ShellTests、IncrementalTests、RetentionTests 分别检查窗口和安全启动、增量判断、缓存保留策略。按住 Shift 启动或使用 --safe-mode 仅在当前会话绕过部分偏好，不更改受保护位置和数据目录。工具按需加载，关闭主窗口后退出。
- 安装助手在“打开轻检”前重新核对安装记录、程序、助手和说明文件。升级时保留上一版并复核可恢复文件。便携版的更新和恢复仍由单文件流程负责。

## 3.3.0 的体检复查与清理报告

体检结果在主窗口显示，按评分指标展示两次完整体检的差异。异常复查只测相关指标，退出页面时取消。测试 HealthReviewTests 和 CheckSummaryTests 包括评分边界、恢复时间、局部复查、导航及清理选择保留。

CleanupPlusTests 和 ResultOverviewTests 核对占用文件复查、清理影响、缓存来源汇总、隔离占用和失败报告。AdaptiveScanTests 检查负载变化与取消。ToolLibraryTests 验证收藏、最近使用和窗口样式。ExitTests 在关闭窗口后核对主动提醒计时器和界面线程退出。

SelfCheckTests 验证程序与配置自检、修复前备份、更新出错时恢复旧版和冲突保护。安装版在提交前复核安装记录。自动恢复依赖更新进程能够执行恢复步骤，无法涵盖断电与强制终止。

## 3.2.0 的精简首页与结果列表

首页突出评分、上次体检的提示和“一键体检”。默认常用入口为垃圾清理、磁盘空间、驱动更新和备份与恢复，保留用户已自定义的常用工具。其他功能可从“全部工具”或 Ctrl+K 搜索进入。

体检完成后，先展示本次结果和需要核对的项目。清理扫描结束后，先展示清理建议，详细清单仍可查看路径、保护依据和已选范围。未完成的检查应标明状态。切换列表不应改变勾选或绕过删除确认。

在 build 目录运行 FocusHomeTests、CheckSummaryTests 和 ResultOverviewTests，分别检查首页、体检结果和清理列表。用隔离样本核对未体检、检查未完成、没有推荐项和存在推荐项的显示。另检查深浅主题、小窗口与原有工具入口。

## 3.1.8 的空注册表项来源追踪

RegistryOrigin 对删除后再次出现的空项只读查询已有的 Sysmon 事件 12 和可访问的 Windows 安全日志。核对删除时间与完整路径。仅将直接的新建记录作为确认依据。访问、写值和组件版本等线索不能证明创建。共享宿主进程也可能无法对应到具体软件。

查询范围为最近 7 天内晚于上次删除的记录。每次最多读取 2048 条 Sysmon 事件与 512 条安全事件，循环查询预算为 1.5 秒。权限不足、记录不完整或时间不明确时可能找不到来源。软件安装目录的匹配仅作参考。

在空项的「详情」或清理后的「处理结果」中点「追踪来源」可启动 5、10 或 30 分钟的 Windows 事件跟踪（ETW）。先开始追踪，再打开要排查的软件。RegistryTrace 区分新建和打开已有项，无法解析完整路径时不归因。TraceHost 通过同账户的临时管道联系管理员子进程，核对双方进程身份。首次捕获、停止、到时或断开连接后结束。结果仅供本次查看，不安装服务，不修改审核策略。

隔离测试使用 RegistryOriginTests、RegistryTraceTests 和 OriginUiTests。检查不同用户和路径的区分、记录缺失时的提示，以及停止与关闭行为。

## 3.1.7 的空项重建保护

扫描和删除确认后都会复查保护状态。EmbeddedBrowser 只针对 Chrome 根项和 Extensions 容器，核对内置 Chromium 组件的版本信息和当前账户的版本记录。不启动组件，也不读取浏览数据。版本吻合不能证明具体写入方。

RemovalReview 在清理结束时只读复查本批成功删除的空项。DeletedKeyIndex 在后续扫描时按完整注册表路径核对成功清理记录、加密备份凭据和还原标记。发现重现或还原的空项后，禁止自动及手动选择。仅有备份文件或失败记录不算删除成功。无需常驻监控，判断依赖仍保留的本机记录。

读取上限为 16 MiB 操作日志、16384 条空项成功记录、512 个备份目录和 1024 份凭据。历史不完整时暂时保护未能核实的空项。用 EmbeddedBrowserTests、DeletedKeyIndexTests、RemovalReviewTests、PastInstallTests 和 DesktopTests 运行隔离验证。

## 3.1.6 的历史遗留核实

PastInstall 与 HistoryProbe 在扫描时只读核对旧程序的 Windows 兼容性记录。仅按候选程序的确切路径检查非空二进制值是否存在，不枚举其他程序历史，不读取其内容，不生成跟踪卸载凭据。历史候选限当前用户的普通软件空项，至少 24 小时未写入，安装登记、程序目录和运行进程复查无冲突。

Chrome 仅匹配 Google\Chrome\Extensions。要求存在一个标准路径的主程序记录，Google 更新组件的 lastrun 表明上次使用已满 7 天。检测其他通道、策略、程序注册及目录。其他桌面软件要求厂商和产品名与标准安装路径逐段一致，并有同一目录的同名主程序及卸载程序记录。可能遗漏便携版或自定义安装。删除前重新读取同一份证据，仍需风险确认、空项与时间戳检查及备份。

历史规则的隔离测试为 HistoryProbeTests、PastInstallTests、KeyUsageInventoryTests 和 DesktopTests。

## 3.1.5 的空注册表项关联核实

3.1.5 引入的跟踪卸载规则只针对当前用户的软件专属项。卸载前须有该项与软件登记、安装目录精确对应的证据。卸载后须验证该项从有值变为空项，原登记及安装目录都已消失，复核未发现冲突。没有跟踪记录时，3.1.6 可另行核对历史证据。用户可在详情中查看依据。

推荐结果不能证明其他应用绝不会依赖该项。处理前仍需单独确认注册表风险，逐项复核并校验备份。用隔离样本覆盖完整证据、仅有卸载入口记录、同名冲突、重装、空项再次变化和读取失败，确认有疑问时不会自动勾选。

## 3.1.4 的自动核实与默认推荐选择

清理扫描结束时，以只读方式核对推荐文件是否仍符合原有规则，检查占用和保护状态。默认只勾选通过核实的推荐项。占用中、已保护、仅查看、需核对及核实失败的项目均不自动勾选。结果页显示推荐项的勾选状态，没有推荐项时说明为何已选 0 项。

3.1.4 同时复查空注册表项和疑似卸载残留，当时仅判断登记状态，注册表项须手动勾选并确认。3.1.5 增加了上述关联核实。

用隔离样本检查混合结果、没有推荐项、文件已被占用或状态已变化等情况。手动取消后切换分类和搜索不应重新勾选。点击“仅选推荐”应恢复默认选择并取消其他勾选。删除前仍需用户确认。

## 3.1.3 的体检扣分明细

点击首页的体检评分数字或圆环，核对上次体检的磁盘余量、驱动缺失、系统关键事件和内存占用，以及对应的扣分和建议。每项扣分沿用 CheckReport 的规则。核对关键事件时，时间范围以体检时刻为准，查看明细不会刷新分数。

用隔离样本检查满分、单项扣分、多项扣分和数据不完整的情况。单独出现 1 条系统关键事件时应为 95 分。核对原体检时段内外的事件，确认后来的事件不会改变上次评分。检查日志不可用时仍能说明原记录的扣分。

## 3.1.2 的深色模式文字显示

修复下拉框和列表选中项的文字对比度。切换深色和浅色模式后，检查“显示与性能”中收起和展开的下拉框，以及列表选中、悬停时的文字和背景。

## 3.1.1 的安装进度与结果提示

- 安装助手按实际步骤报告进度，提交变更前可取消。开始提交后需等待结束。成功后可以点“打开轻检”，取消与失败各有提示，失败原因可复制。
- 在 build 下使用隔离样本验证首次安装、升级、取消和失败。检查快捷方式默认值与原选择、提交期间的取消限制、失败时旧版是否保留，以及成功后打开的程序路径和版本。

- 在 build 中分别运行安装助手的 SetupTest 和 SetupUiTest。前者核对备份、提交、回滚和快捷方式，后者通过真实窗口按钮检查进度、取消、失败、重试与启动前核验。测试使用隔离目录，并替换账户登记、快捷方式创建和启动进程的操作。

## 3.1 的新增模块与验证

- ToolShelf.cs、Accent.cs 和 HealthCard.cs 负责首页、搜索、自定义工具、主题和数值诊断摘要。运行档位与扫描档位独立设置。默认轻量运行，极简运行跳过启动检查和定时任务。只有主动提醒模式在总览可见时使用定时器。
- 文件工具增加可下钻的面积图、下载目录整理与游戏缓存筛选。AppMove.cs 读取软件列表并引导使用 Windows 移动应用。AppRemnants.cs 只读复查配置目录。恢复中心只接受本账户可核验、未被占用的原路径。重启后仅提供受限的空注册表项直接还原。
- UpdateDistribution.cs 负责校验分享包、更新记录和连接诊断。安装助手会保留已有 .qjupdate 关联。便携版可用文件参数导入。发布时只将 site 中五个文件上传。
- 在 build 中运行 MinimalTests、Safety31Tests、AppReviewTests、StoragePlusTests 和 DistributionTests。正式打包后向 DistributionTests 和 UpdateBundleTests 提供完整的 .qjupdate 路径，复核安装助手关联、手动检查和旧版升级。测试仅使用隔离数据。

## 3.0 的新增模块与验证

- Dashboard.cs、Capacity.cs、SpaceHistory.cs 管理显示、托盘、游戏模式、通知、目录变化和系统盘扫描。容量趋势与目录记录保存在当前数据目录。系统盘扫描使用独立范围，重新扫描延续该范围。
- ScanControl.cs、DigestIndex.cs、CleanupBatch.cs 和 RecoveryCenter.cs 负责扫描控制、摘要复用、清理前清单及按批次还原。缓存仅辅助筛选，隔离重复文件前会重新核对内容。清单和摘要用当前账户 DPAPI 保护。永久清理不可撤销。
- HardwareActions.cs、HardwareMaintenance.cs 和 UpgradeApps.cs 提供维护工具。WinGet 和网络连通性检查仅按需发起，不自动安装软件。系统保护、创建还原点与恢复使用 Windows 界面。
- ReleaseFeed.cs、UpdateTools.cs 支持可选的备用 signed.txt、离线更新、历史管理和便携版恢复。离线包只容纳 signed.txt、QingJianSetup.exe、QingJian.zip。三者必须来自同一签名版本，按 ZIP 格式打包为 .qjupdate。安装助手管理迁移和上一版本的恢复，不迁移用户数据。
- 在 build 目录中运行 DashboardTests、ScanUpgradeTests、ServiceTests、UpdateBundleTests 等隔离测试。生成交付包后附上 .qjupdate 路径再运行 UpdateBundleTests。验证同版和低版本不能覆盖当前程序，校验失败时不能继续安装。

## Windows 正式代码签名

普通编译无需安装签名工具。要核对或使用 Windows 代码签名，可从 [Windows SDK](https://developer.microsoft.com/windows/downloads/windows-sdk/) 安装 x64 签名工具。脚本会验证工具的微软签名。

取得公信机构签发的代码签名证书后，按签发机构说明将证书关联到当前用户或本机的“个人”证书库。硬件令牌需连接并安装厂商组件。此流程适用于 Windows 证书库可用的签名密钥。仅提供独立 API 的云签名服务需要单独对接。不要导出私钥，不要把 PIN 或密码写入脚本或发给他人。

在 PowerShell 7 中进入本文件所在目录，先运行检查。没有证书时可以只做检查，不会签署文件或购买服务。

~~~powershell
.\check-signing.ps1
~~~

根据输出核实发布者及有效期。确认这是自己授权使用的证书后，再用它的 40 位公开指纹执行正式签名。首次切换正式签名要先递增程序版本，不要覆盖已发布的相同版本。

~~~powershell
$id = (Read-Host '请输入已核对的证书指纹').Trim()
.\check-signing.ps1 -SigningThumbprint $id
$release = .\publish.ps1 -SignFeed -SigningThumbprint $id
~~~

脚本先签主程序，再将它嵌入安装助手并签署安装助手。两处签名均使用 SHA-256，向 [DigiCert 时间戳服务](https://knowledge.digicert.com/general-information/rfc3161-compliant-time-stamp-authority-server) 请求 RFC 3161 时间戳。硬件令牌若要求 PIN，仅在厂商本机对话框里授权。脚本检查签名身份、Windows 信任状态、时间戳和 [SignTool 验证结果](https://learn.microsoft.com/zh-cn/windows/win32/seccrypto/signtool)，失败时停止。正式包验证后才计算更新清单。保留本地 windows-signer.txt 供打包复核，不把它上传到网站。

-Certificate 参数留给开发时的自签名测试。正式签名后继续沿用发布者身份，不要因校验异常而退回自签名。Windows 本机信任状态不代表每台电脑都信任该身份。新程序仍可能出现 [SmartScreen 提醒](https://learn.microsoft.com/zh-cn/windows/apps/package-and-deploy/smartscreen-reputation)。

脚本只做本地打包。web 子目录中 QingJianSetup.exe、QingJian.zip、latest.txt、signed.txt 四个文件应与更新过的下载首页一起作为同一版本部署到 [原站](https://qingjian-updates.mighty-cream-5687.chatgpt.site)。首页可用 site-index.html 模板，替换版本、两个校验值、清单链接和升级说明。只发布这些文件。部署前后均要核验两个包和清单。

signed.txt 依次包含四段版本号、安装包 SHA-256、便携包 SHA-256、主程序 SHA-256 和发布者签名。latest.txt 保留前三行供旧版查询。固定站、用户明确配置的备用站和离线包都必须通过同一发布公钥验证，升级版本必须高于本机。“其他地址”仅允许手动下载。站点需支持无凭据、无重定向的 HTTPS 直链，清单不超过 1 KB，单个下载包不超过 32 MB。程序仅在用户选择更新后才下载和替换文件。

## Windows 自动回归

每次推送、拉取请求和手动触发 Windows CI 时，先用 `build.ps1 -Setup` 编译未签名的主程序和安装助手，再用 `-Test` 逐项编译 [测试脚本](tests/Invoke-CI.ps1) 中列出的用例，在 `build` 目录运行。可在 Windows 的 PowerShell 7.2 及以上版本中从仓库根目录复现。

```powershell
.\tests\Invoke-CI.ps1
```

驱动测试使用模拟数据和接口，清单验签使用内置样本。StoragePlusTests 只运行 `--data-only`，其他用例均不传参数。新增用例前需核对默认入口和副作用。需要桌面交互、真实设备、联网、注册表事务或发布凭据的检查留给人工验证。流程不启动主程序或安装助手，不签名、不发布。

单次编译或运行超过 120 秒即判失败。测试失败后继续检查其余用例，最后汇总失败项。失败时可在对应的 Actions 运行页下载 `windows-ci-logs-*`，保留 14 天。先看 `summary.log`，再检查对应的标准输出和错误日志。本地日志在 `artifacts\qingjian-ci-logs`，测试样本留在 `build`，均无需提交。

## 开发测试

编译测试时传入测试类名，进入 build 目录后运行测试。

```powershell
.\build.ps1 -Test FileScannerTests
Push-Location .\build
try { .\FileScannerTests.exe } finally { Pop-Location }
```

测试程序和样本仅用于开发，无需随便携版分发。

- FileScannerTests、AppCacheScannerTests、DriveJunkScannerTests、FolderScannerTests、ReportTests 使用人工样本。GuardTests 还在内存中验证 UTC 时区注册表数据的只读序列化。
- DiskCatalogTests、EmptyKeyScannerTests、LeftoverScannerTests 与 DesktopTests 包含本机只读检查。DesktopTests 在当前工作目录生成截图和图标，请先切换到 build 子目录再运行该测试，以免覆盖源码目录的图标。
- TransactionTests 用独立事务测试临时项的备份、删除、还原和同名冲突，最后回滚并核对测试项不存在，不提交任何测试注册表变更。
- MaintenanceTests 测试版本对比、地址解析、下载校验与防覆盖。加 --live 仅读取系统任务信息并在内存中生成任务定义，在测试目录写入体检结果。不会注册实际任务。
- FeedSignatureTests 可传入 signed.txt 路径校验签名和异常输入。ChannelTests 可传入本次发布的 web 目录做本地验证，或传入 --live 验证线上清单和两个包。它不会启动安装程序。
- StartupUpdateTests 使用隔离设置验证离线启动、关闭检查、取消和手动检查。传入 signed.txt 路径可验证版本比较、弹窗和请求复用。用较低版本号的测试副本验证新版提醒，测试只点击“稍后再说”。
- DataLocationTests 和 PathUiTests 分别验证数据目录切换和路径设置界面。请从 build 目录运行，使用隔离样本，不要用实际用户数据测试。
- DriverInventoryTests 默认验证模拟清单。加上 --live 参数可额外只读查询本机 WMI，控制台只输出统计值。DriverReportTests 使用人工样本验证报告输出。
- DriverSearchTests、DriverPolicyTests、DriverInstallerTests 使用模拟更新数据和接口验证查询、匹配、许可、失败和重启处理。它们不访问在线更新源，也不下载或安装真实驱动。通过模拟测试无法证明特定电脑上的安装一定成功。
- HardwareTests 默认使用模拟数据检查负载、设备状态、启动日志解析和报告编码。可加 --live 读取本机汇总值，或加 --ui 只读测试四个窗口的加载与关闭。
- StorageTests、VaultTests 使用临时样本检查文件分组、复核、保护名单、隔离、还原、同名冲突、内容变化和永久清理等情况。测试会创建沙箱文件，请在 build 子目录运行。
- UpgradeTests 使用模拟备份文件、操作记录和应用登记，验证清单校验、驱动分类、厂商匹配和卸载后复核逻辑。不会运行卸载程序或操作实际驱动。

## 安装助手的隔离测试

可在仓库根目录运行下列命令，编译并测试安装助手。测试使用独立的样本目录和模拟回调，不会更改本机的安装登记或快捷方式。

~~~powershell
.\tests\Test-Setup.ps1
~~~

可选的 Windows 签名流程测试需要安装 Windows SDK 的 SignTool。运行命令为 .\tests\WindowsSigning.Tests.ps1。

## 相关 Windows 接口

- [回收文件](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nf-shobjidl_core-itransfersource-recycleitem)
- [在事务中打开键](https://learn.microsoft.com/en-us/windows/win32/api/winreg/nf-winreg-regopenkeytransactedw)
- [在事务中删除单个键](https://learn.microsoft.com/en-us/windows/win32/api/winreg/nf-winreg-regdeletekeytransactedw)
- [Windows 设置入口](https://learn.microsoft.com/en-us/windows/apps/develop/launch/launch-settings)
- [Windows 驱动器分类](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-getdrivetypew)
- [Windows 如何选择设备驱动](https://learn.microsoft.com/en-us/windows-hardware/drivers/install/how-windows-selects-a-driver-for-a-device)
- [Windows Update Agent 驱动更新接口](https://learn.microsoft.com/en-us/windows/win32/api/wuapi/nn-wuapi-iwindowsdriverupdate)
- [Windows Update Agent 查询、下载与安装流程](https://learn.microsoft.com/en-us/windows/win32/wua_sdk/searching--downloading--and-installing-updates)
- [显卡专用显存字段](https://learn.microsoft.com/en-us/windows/win32/api/dxgi/ns-dxgi-dxgi_adapter_desc1)
- [存储可靠性计数器](https://learn.microsoft.com/en-us/windows-hardware/drivers/storage/msft-storagereliabilitycounter)
- [Windows 图形引擎负载](https://devblogs.microsoft.com/directx/gpus-in-the-task-manager/)
