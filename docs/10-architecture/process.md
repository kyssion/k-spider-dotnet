# k-spider-process 技术文档

> 状态：已确认
> 最后更新：2026-12-23

## 定位与职责

[0021-article-processing.md](../20-adr/0021-article-processing.md) 选择独立批处理。只读成功详情，写入 [data-model.md](data-model.md)「模型」定义的文章结果。服务不访问外站。

## 结构与约定

解析器按来源注册，首批处理统计局最新发布、新浪财经、每日经济新闻的 HTML。每种解析器有稳定编码和正整数版本。修改提取语义需递增版本。未识别的来源保留原文，等待新增解析器。

## 核心流程

1. 默认增量运行处理一个有界批次，按详情更新时间和主键升序选择。逐行比对原文更新时间和解析器身份，缺失、版本不同或失败到期的记录可选。下次仍扫描较早的缺口，覆盖晚提交和其他批次锁定的行。
2. 每批在同一事务内锁定所选详情，增量模式跳过其他事务持锁行。解析纯文本并按详情主键覆盖结果。新输入或新解析版本从零计错。解析失败按分钟指数退避，最长一小时。数据库故障回滚整个批次。
3. 指定闭区间重放时忽略成功标志和退避，按编号升序分批执行至区间末尾。重放等待已锁行，每批独立提交并替代原结果。中断时可重跑原区间，已提交批次不会回滚。

## 数据与接口

只消费 `data_detail.exec_status='success'`。输出表结构见 [001_business_tables.sql](../../db/001_business_tables.sql)。不修改采集执行状态，不提供 HTTP 端点。

## 配置

连接串由 `Database:ConnectionString` 注入。命令见 [dev-workflow.md](../30-guides/dev-workflow.md)「常用命令」。默认批量 100，范围 1–1000。退出码 0 表示本次成功或无待办，1 表示参数、配置、取消或存储异常，2 表示存在解析失败。

## 测试与守门

验收要求见 [0010-article-batch.md](../40-specs/0010-article-batch.md)，数据库测试单独执行。解析器与事务回归见 [ArticleTests.cs](../../tests/k-spider-process-tests/ArticleTests.cs)。

## 待确认事项

未来是否作为 process 节点接受任务包，以及是否提供分析查询接口。

## 相关文档

- [crawler.md](crawler.md) 维护采集边界。
- [roadmap.md](../00-overview/roadmap.md) 维护 M4 进度。
