# RailTimetable · 列车时刻表查询

在 Windows 和 Android 上查询中国铁路计划时刻，查看从任一车站可以直达哪些地方。

**[下载 Windows 版（EXE）](https://github.com/WQgcx/RailTimetable/releases/latest/download/RailTimetableOpen.exe)** · **[下载 Android 版（APK）](https://github.com/WQgcx/RailTimetable/releases/latest/download/RailTimetable.apk)** · [发布说明与 SHA-256 校验值](https://github.com/WQgcx/RailTimetable/releases/latest) · [软件主页](https://wqgcx.github.io/software/)

- **Windows 版（EXE）** 需要 .NET Framework 4.8。直接运行 `RailTimetableOpen.exe`，无需安装。支持多站合并和两趟列车的路径对比。查询单趟列车详情时会按需访问 RailGo V2。
- **Android 版（APK）** 需要 Android 6.0 及以上。安装 `RailTimetable.apk` 后打开「列车时刻表 · 公开版」。支持离线查车次、查车站、绘制单站可达图和导出 CSV 与地图。仅在从 GitHub 更新时刻表时联网。

两个版本均内置 [Chinese Railway GTFS 2026 年 12 月 26 日版](https://github.com/wensimehrp/chinese-railway-gtfs/releases/tag/gtfs-20261226-081537)，可查询从今天起的 15 天（含今天，按北京时间计算）。若时刻表未覆盖查询日，请点击「更新时刻表」，从 GitHub 下载最新时刻表或导入本地的 `output_gtfs.zip`。

列车路径根据时刻表和线路数据推算，实际开行情况请以铁路公告为准。

本仓库仅提供 Windows 版源码、示例和编译步骤。自行构建请参阅[编译与运行](#编译与运行)。

软件采用[非商业使用许可（第 2 版）](LICENSE)，允许非商业使用、修改和再分发。再分发时须保留版权声明和许可，商业使用须事先取得书面许可。[第三方数据和服务](THIRD_PARTY_NOTICES.md)沿用各自的许可和使用条款。

## 文件校验

在[对应版本的发布说明](https://github.com/WQgcx/RailTimetable/releases)中查看 `RailTimetableOpen.exe` 和 `RailTimetable.apk` 的 SHA-256 校验值，以及 APK 签名证书的 SHA-256 指纹。

Windows 版（EXE）未进行数字签名。Android 版（APK）的包名为 `cn.timetable.mobile.open`。

## 示例

![上海与拉萨之间的 Z164、Z166 次列车路径图，14 站往返都停，3 站单停](docs/shanghai-lhasa.png)

以 2026 年 12 月 31 日始发的 Z164 和 Z166 为例，实心点表示两趟车都停，橙色空心点表示仅一趟停靠。洛阳、咸阳和宝鸡只出现在这份去程表里。图中路径按停站推算。

示例取自 [Chinese Railway GTFS](https://github.com/wensimehrp/chinese-railway-gtfs)（[CC BY 4.0](https://creativecommons.org/licenses/by/4.0/)）。轨道 © [OpenStreetMap contributors](https://www.openstreetmap.org/copyright) · ODbL 1.0，地形来自 Natural Earth。

## 编译与运行

在装有 .NET Framework 4.8 的 Windows 上，打开[发布页](https://github.com/WQgcx/RailTimetable/releases)，在对应版本的 **Assets** 中下载并解压 **Source code (zip)** 或 **Source code (tar.gz)**。如需主分支的最新代码，可使用 Git 克隆仓库。保留目录结构和 `output_gtfs.zip` 原包。在包含 `build.cmd` 的文件夹打开 PowerShell，执行以下命令。

```powershell
.\build.cmd
.\RailTimetableOpen.exe
```

构建使用系统自带的 .NET Framework C# 编译器，无需 Visual Studio 或联网。程序内含公开时刻表、车站名录、线路与底图，首次启动无需账号、Cookie 或 API 密钥。若查询日不在内置快照内，请先[更新时刻表](#手动更新)。

## 联网与隐私

Android 版在本地完成查询和绘图。下表列出 Windows 版的网络行为。

| 操作 | 网络行为 |
| --- | --- |
| 启动、查站、绘制整站或多站可达图、导出 | 本地处理，整站绘图不会逐车发起请求。 |
| 打开一趟车、按车次查询、指定合并车次 | [RailGo.cs](RailGo.cs) 按需向 `rg-api.zenglingkun.cn` 的 RailGo V2 发送车次号和日期。可用时回退到本地记录。 |
| 主动更新时刻表 | [GtfsStore.cs](GtfsStore.cs) 从 GitHub Releases 及其附件域名获取指定的 GTFS 文件。也可选择本地 ZIP 离线导入。 |

## 离线验证

```powershell
.\build.cmd test
.\OpenChecks.exe map
.\OpenChecks.exe calendar
```

三步分别检查日期边界、跨日与车次匹配等基础功能，单站、多站、单车与往返绘图，以及当前 15 天的全量站次。最后一项只读仓库内置快照，日期超出覆盖范围时会报告缺失。程序里更新过的本地缓存不参与该测试。

## 查询和绘图

以下说明以 Windows 版为例。

按车站查询使用本地 GTFS。按本站的发车日期列出停站，终到站按到达日期。当天途经本站、但在今天以前已始发的车次，从本地时刻表还原，不发起超出日期范围的查询。跨午夜和多天行程会在全程表中显示天数。

按车次查询使用始发日。点击站表内的一趟车、按车次查询或手动指定合并车次时，才会按需查询 RailGo V2。复车次可输入其中一个号码。同号列车出现多份时刻表时，请按始终点和停站选择。程序仅用能唯一识别所选列车的号码查询，无法区分时使用本地表。若在线数据无法确认开行日、与所点车站不符或暂时不可用，程序尽量回到本地记录。查看来源可区分在线与本地结果。本地表不提供逐站变号信息，因此可能显示 Z164/Z165 这样的复车次全称。

整站和多站可达图使用本地已发布的停站和本次已看的匹配记录，不会逐车联网。单车路径图与合并路径图使用所选全程表。车站旁的车次号带 ✓ 表示本次已查看。手动修改经由只影响该地图。遇到可能走多条线路的区间，可在地图窗口调整。

当前一区间的选择导致后续区间折返、明显绕远或接续不通时，程序会回看同一趟列车的相邻区间。替代经由须符合停站顺序、时分和换线限制，能连续绘制后才整段采用。人工选定和按票价核定的区间保留原选择。

保定方向可经柳辛庄接石家庄北，鹰潭方向可经梁家渡、向塘西接京九线南段。两处补充联络线的里程按底图估算，仅供选路。时刻表列有石家庄或向塘时仍保留该停站。大河沿的必要调向不变。

列车停靠或通过宁国南站时均禁止换线。G、T、K 字头列车禁走皖赣线，Z、N、V 字头列车禁走宣绩高速线。以上规则双向适用，Windows 版在生成候选经由和应用人工调整时也会检查这些限制。

2026 年 12 月 28 日调图后，X、G、T、K 字头禁走陇海线，按始发日判断车次类别。Z、N、V 字头禁走沪昆高速线。调图前始发、28 日或以后仍在运行的 Z、N、V 列车也按普速车全程选路。缺全程表时按已知的始发日和站表日期判断。两条限制均保留指定枢纽的必要接续，例如郑州至圃田西。程序按相邻节点逐段检查，自动选路、候选、手动补录和批量调整执行相同的限制。

辛集方向与深州方向的列车可经贡家台、邢贡联络线、邢家村直通，双向适用。时刻表列有衡水站的列车仍进站。联络线采用底图估算里程，仅用于选路。

城阳的青荣场经刘家线路所、柘车河线路所接青荣城际。青岛北往蓝村可经城阳走胶济普线。胶州北方向仍可经即墨、胶荣联络线接青荣城际。经潭岗往京九线南段的车按向潭线、向塘西、京九线绘制，站内相近走法合并显示。

自动选路优先在相邻停站之间顺向通过。程序先看站所位置，再用站区外的底图轨迹判断换线是否接近原路折回。即使折返路线里程更短或少换一次线，也会优先尝试符合停站、时分和接续限制且能完整绘制的顺向路线。没有可靠替代时保留原方案。时刻表要求停靠的车站可以正常换向。可在「调整经由」里勾选「显示折返候选」，或逐个结算点选线时勾选「允许换向」。

## 使用公布票价辅助选路

部分地图会显示「核对票价」。先按车次或站名筛选，再按区间出发日选择你已核实的成人公布票价。京津城际要求二等座与一等座同时吻合，运行时分按终点和停站数分别核验，容差为前后各 3 分钟。京哈、津山及沈山方向按区间硬座公布票价判断。折扣票价、未确认或无匹配时留在「未核对 / 不匹配」。核价结果只用于当前地图，不会增加停站、覆盖手动选路或套用到其他车次。本程序不联网查价。

## 手动更新

点击主页底部「更新时刻表」，可直接从项目的 [GitHub Releases](https://github.com/wensimehrp/chinese-railway-gtfs/releases) 获取最新的 `output_gtfs.zip`，也可导入同名的本地文件。无需解压。程序校验数据和版本，成功后将整包保存到当前用户本地应用数据目录下的「列车时刻表查询-公开数据版」子目录。更新失败保留已有数据。重开应用后若本地包损坏，程序会回退到内置表。主题选择单独保存在本机，不保存车次查询历史。

时刻表有更新延迟。若站表未覆盖查询日，请先更新。公开数据包的日历跨度由发布方决定。应用在查询入口独立执行 15 天限制，不将数据包当作权限边界。

## 公开数据及使用要求

[RailGo](https://railgo.dev) 提供手动查询的车次详情。请阅读并遵守 [RailGo 数据服务文档](https://api.railgo.dev/) 的使用要求。保持合理请求频率，缓存重复请求，不批量抓取，不提供公开中转，不设置数据付费门槛，不用于文档所禁止的直接获利服务。公开展示数据、生成图片或文字时保留明显的来源和链接。程序对请求串行排队，两次请求开始时间至少相隔 2 秒。成功结果在进程中缓存 30 分钟，复车次共享缓存。失败短暂缓存，限流时退避，不自动重试。地图和 CSV 已保留相应署名。

本地时刻表来自 [wensimehrp (Jeremy Gao) / chinese-railway-gtfs](https://github.com/wensimehrp/chinese-railway-gtfs)，使用 [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/)。查询时按日历整理停站和复车次，合并完全相同的记录，规范首末站时刻并校正能用前后时刻确认的跨日偏移。输出为整理后的结果。原始包中的车站坐标来自 © OpenStreetMap contributors。

| 文件 | SHA-256 校验值 |
| --- | --- |
| `output_gtfs.zip` | `c615fb3df8d14db8d41892bab8642fefd3a2abad05d5c2126949d41a407cbedf` |

地图数据包括 © [OpenStreetMap contributors](https://www.openstreetmap.org/copyright)（ODbL 1.0）、Natural Earth 以及其他补充图层。请保留署名与链接。数据版本、处理过程和许可见同目录的《铁路地理数据说明》《线路数据说明》《线路数据许可》和《地形底图来源》。
