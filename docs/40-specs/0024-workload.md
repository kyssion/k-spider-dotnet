# 积压可见性与满载保护

> 状态：已实现
> 最后更新：2026-12-24
> 关联 ADR：[0037-workload-and-acceptance.md](../20-adr/0037-workload-and-acceptance.md)

## 目标

操作员能识别换版导致的压力，区分心跳和成功推进。有限资源下新稿、换版和到期失败都可取得机会。

## 非目标

不调整来源许可、原始数据保留、认证或调度流版本。不要求多管理端高可用。

## 用户场景

积压出现时，操作员需要区分节点满载、历史换版和单行锁竞争，判断新稿是否持续入库。

## 契约

见 [admin.md](../10-architecture/admin.md)「加工积压和节点上限」、[process.md](../10-architecture/process.md)「周期与重放作业」和 [crawler.md](../10-architecture/crawler.md)「忙主机等待」。

## 验收标准

- [x] 混合队列按轮次推进，单条批量跨重启公平，局部锁不阻断健康结果，释放后补齐。
- [x] 页面展示分项、最老等待和最近成功，旧心跳缺失时显示未知。数量改变不产生恢复。
- [x] 关键词按字面匹配，翻到空页仍有精确总数。所有构建资源保留原有限制。
- [x] 节点满载时不提前消耗进度或重试，释放后可以继续，主机忙时允许独立来源回填。

## 边界与异常

包含迟提交、锁竞争、主机冷却、停止进程与跨版本还原。工程与部署取舍见 [0037-workload-and-acceptance.md](../20-adr/0037-workload-and-acceptance.md)。

## 验收结论

2026-12-24 本机隔离 PostgreSQL 16.11 对照，回归入口见 [issue-tracker.md](../00-overview/issue-tracker.md) #58 至 #63。单批限制为 1 时重建仓储后仍能轮转。仅锁故障或历史行时连续两轮有心跳，解除后补齐。容量设为 2 时，100 个到期渠道只建两单，单槽竞争只成功一次。

- 30 万条当前版本结果连续三轮空转，详情读取由 2700018 行次降至 900006，仍需每轮扫描一次以识别晚提交与换版。三轮分别为 158、158、156 毫秒。
- 同机使用十万篇每篇三千汉字的重复样文，请求预热后取三次中位数。每页 20 条的首页从 54 降至 13 毫秒，关键词 absent 无匹配从 700 降至 332 毫秒。检索对照仅替换 [PostgresArticleRepository.cs](../../src/k-spider-admin/Repository/Postgres/PostgresArticleRepository.cs)。[OperationsLiveTests.cs](../../tests/k-spider-admin-tests/Live/OperationsLiveTests.cs) 核对转义、大小写与越界总数。样文压缩率、并发量和部署资源会影响耗时，未设生产时延承诺。
- 十条路由冷启动实测中，首页 JS gzip 为 128596 字节，原文、文章和运行保障页为 139880 字节。全包 JS gzip 139880 字节，CSS 原始 39688 字节。前端统计见 [check-bundle-budget.mjs](../../web/scripts/check-bundle-budget.mjs)，原始与 gzip 限制仍由 [bundle-budget.json](../../web/bundle-budget.json) 定义。平台与实站边界见 [testing.md](../30-guides/testing.md)「发布演练」。
