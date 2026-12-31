# 数据来源与第三方条款

[研究许可](LICENSE)的限制只适用于作者有权许可的原创代码、测试与构建脚本。下列资料和服务各自适用原有条款。读者可以直接从本仓库获取随附的机器可读数据，按相应许可单独使用。原许可允许的复制、修改、分发和商业使用权利不受本项目代码许可限制。

| 内容 | 来源和处理 | 许可与说明 |
| --- | --- | --- |
| [内置 GTFS](output_gtfs.zip) | Jeremy Gao (wensimehrp) 的 [Chinese Railway GTFS](https://github.com/wensimehrp/chinese-railway-gtfs/releases/tag/gtfs-20261226-081537)，保留上游原包。程序在本地合并相同记录，处理跨日、复车次及首末站时刻。 | [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/)，[许可文本](线路数据许可.txt)。车站坐标源自 OpenStreetMap。 |
| 客运线路及里程 | 从 [lines.json](https://github.com/wensimehrp/chinese-railway-gtfs/releases/tag/gtfs-20261124-112841) 整理站序和里程，另有接轨校核和修订。 | 上游电子线路表采用 CC BY 4.0。版本、改动与补充来源详见[线路数据说明](线路数据说明.txt)。 |
| 站名、电报码、拼音、接算关系 | `stations.tsv`、`station-pinyin.tsv` 等为根据铁路公开车站名录整理的本地查询索引。接算关系参考[黄河铁路网](https://jprailfan.com/tools/stat/)等资料交叉核对。 | 未确认这些补充资料另有统一开放许可。使用时请单独核对原始来源。 |
| [轨道地理数据库](rail-geography.bin.gz)、[站区接续表](station-track-turns.tsv) | © [OpenStreetMap contributors](https://www.openstreetmap.org/copyright)，经 HOT/HDX、Open CR Map Data、Geofabrik 提取、合并、简化并校核。 | OSM 改编数据库依 [ODbL 1.0](https://opendatacommons.org/licenses/odbl/1-0/) 提供。见[铁路地理数据说明](铁路地理数据说明.txt)及[来源记录](release-sources.json)。 |
| 地形 | [Natural Earth](https://www.naturalearthdata.com/about/terms-of-use/) 晕渲底图和 [GMT Earth Relief](https://www.generic-mapping-tools.org/remote-datasets/earth-relief.html) 高程数据，按区域裁切处理。 | Natural Earth 为公有领域。SRTM15+ 参见 [Tozer 等，2019](https://doi.org/10.1029/2019EA000658) 和[地形底图来源](地形底图来源.txt)。 |
| 在线单车详情 | 应用户请求调用 [RailGo](https://railgo.dev) V2。 | 遵循 [RailGo 服务要求](https://api.railgo.dev/)，保留署名和链接，勿批量抓取或公开转发接口。 |

README 的示例图由本地 GTFS 和上述地图资料生成，图上日期为示例所用的始发日。地图中的路线按停站推算。公开展示数据或地图时请保留对应的来源、署名与链接。
