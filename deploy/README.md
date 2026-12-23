# deploy

发布、配置、托管和回滚步骤见 [dev-workflow.md](../docs/30-guides/dev-workflow.md)「自包含发布与恢复演练」和「Linux 托管与版本回滚」。

| 文件 | 用途 |
| --- | --- |
| [k-spider-admin.service](k-spider-admin.service) | 管理端和调度 |
| [k-spider-crawler.service](k-spider-crawler.service) | 采集节点 |
| [k-spider-process.service](k-spider-process.service) | 周期加工 |
| [verify-restore.sql](verify-restore.sql) | 停写后的备份恢复核对 |

v1 的 systemd 单元已归档到 `src/k-spider-dotnet-old/legacy-deploy/`，不作现行部署依据。
