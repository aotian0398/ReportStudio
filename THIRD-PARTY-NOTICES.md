# Third-Party Notices

ReportStudio 本身以 [MIT + No Capture License（MITNC-1.1，source-available，非 OSI 开源）](LICENSE) 发布。项目依赖、打包的字体与构建工具仍归各自作者所有，并遵循各自许可证。下表是主要直接依赖的许可证摘要（版本见 `src/ReportStudio.Core/ReportStudio.Core.csproj`、`src/ReportStudio.Web/ReportStudio.Web.csproj`、`frontend/package.json` 与锁文件）；传递依赖请以 NuGet / npm 包内附带的许可证文本为准。

## Backend (.NET)

| Component | Version | License |
| --- | --- | --- |
| .NET / ASP.NET Core | 11.0 | MIT |
| ClosedXML | 0.104.2 | MIT |
| DocumentFormat.OpenXml | 3.3.0 | MIT |
| DuckDB.NET.Data.Full (DuckDB) | 1.4.1 | MIT |
| Microsoft.Data.Sqlite | 9.0.0 | MIT |
| MySqlConnector | 2.4.0 | MIT |
| Npgsql | 9.0.4 | PostgreSQL License |

## Frontend / bundled assets

| Component | Version | License |
| --- | --- | --- |
| Vue | 3.5.x | MIT |
| Vue Router | 4.6.x | MIT |
| Pinia | 2.3.x | MIT |
| Vuetify | 3.13.x | MIT |
| Vite | 6.4.x | MIT |
| TypeScript | 5.6.x | Apache-2.0 |
| @mdi/font (Material Design Icons) | 7.4.47 | Apache-2.0 |

`src/ReportStudio.Web/wwwroot` 包含构建后的前端代码和 `@mdi/font` 字体/图标资源；分发二进制或静态资源时请保留相应许可证与版权声明。

## Development / test only

| Component | Version | License |
| --- | --- | --- |
| Microsoft.NET.Test.Sdk | 17.12.0 | MIT |
| xunit | 2.9.2 | Apache-2.0 |
| xunit.runner.visualstudio | 2.8.2 | Apache-2.0 |

## Full texts

完整许可证文本随对应的 NuGet / npm 包分发，也可在各上游项目仓库中查阅。本文件仅是便于分发的摘要，不替代任何第三方许可证原文；如计划再分发修改版本，请核对锁文件中的所有传递依赖及其许可证。
