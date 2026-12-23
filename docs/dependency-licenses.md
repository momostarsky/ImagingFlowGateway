# 依赖与许可证清单

本文档由 `scripts/ci/generate-licenses.sh` 基于 NuGet 依赖图（含传递依赖）与本地包元数据自动生成，请勿手工编辑。修改依赖后运行该脚本更新；CI 通过 `--check` 校验清单与当前依赖一致。

- 依赖包数量（含传递依赖）：102
- 许可证策略：仅允许宽松/弱 Copyleft 与已登记许可证表达式，拒绝 GPL/AGPL 等强 Copyleft、未知或缺失许可证。
- 说明：`licenseUrl` 来源为包元数据中未提供 SPDX 表达式的旧式许可证链接，已在脚本中按受审映射归一；新出现的未映射链接将被门禁拒绝。

| Package | Version | License | License Source |
| --- | --- | --- | --- |
| BouncyCastle.Cryptography | 2.7.0 | MIT | expression |
| CommunityToolkit.HighPerformance | 8.4.0 | MIT | expression |
| coverlet.collector | 6.0.4 | MIT | expression |
| Docker.DotNet.Enhanced | 4.3.3 | MIT | expression |
| Docker.DotNet.Enhanced.Handler.Abstractions | 4.3.3 | MIT | expression |
| Docker.DotNet.Enhanced.LegacyHttp | 4.3.3 | MIT | expression |
| Docker.DotNet.Enhanced.NativeHttp | 4.3.3 | MIT | expression |
| Docker.DotNet.Enhanced.NPipe | 4.3.3 | MIT | expression |
| Docker.DotNet.Enhanced.Unix | 4.3.3 | MIT | expression |
| Docker.DotNet.Enhanced.X509 | 4.3.3 | MIT | expression |
| fo-dicom | 5.2.6 | MS-PL | expression |
| fo-dicom.Codecs | 6.1.3 | MS-PL | licenseUrl: http://opensource.org/licenses/MS-PL |
| Humanizer.Core | 2.14.1 | MIT | expression |
| Microsoft.AspNetCore.OpenApi | 10.0.16 | MIT | expression |
| Microsoft.Bcl.AsyncInterfaces | 8.0.0 | MIT | expression |
| Microsoft.Bcl.HashCode | 6.0.0 | MIT | expression |
| Microsoft.Build.Framework | 18.0.2 | MIT | expression |
| Microsoft.CodeAnalysis.Analyzers | 3.11.0 | MIT | expression |
| Microsoft.CodeAnalysis.Common | 5.0.0 | MIT | expression |
| Microsoft.CodeAnalysis.CSharp | 5.0.0 | MIT | expression |
| Microsoft.CodeAnalysis.CSharp.Workspaces | 5.0.0 | MIT | expression |
| Microsoft.CodeAnalysis.Workspaces.Common | 5.0.0 | MIT | expression |
| Microsoft.CodeAnalysis.Workspaces.MSBuild | 5.0.0 | MIT | expression |
| Microsoft.CodeCoverage | 17.14.1 | MIT | expression |
| Microsoft.Data.Sqlite.Core | 10.0.16 | MIT | expression |
| Microsoft.EntityFrameworkCore | 10.0.16 | MIT | expression |
| Microsoft.EntityFrameworkCore.Abstractions | 10.0.16 | MIT | expression |
| Microsoft.EntityFrameworkCore.Analyzers | 10.0.16 | MIT | expression |
| Microsoft.EntityFrameworkCore.Design | 10.0.16 | MIT | expression |
| Microsoft.EntityFrameworkCore.InMemory | 10.0.16 | MIT | expression |
| Microsoft.EntityFrameworkCore.Relational | 10.0.16 | MIT | expression |
| Microsoft.EntityFrameworkCore.Sqlite | 10.0.16 | MIT | expression |
| Microsoft.EntityFrameworkCore.Sqlite.Core | 10.0.16 | MIT | expression |
| Microsoft.Extensions.Caching.Abstractions | 10.0.16 | MIT | expression |
| Microsoft.Extensions.Caching.Memory | 10.0.16 | MIT | expression |
| Microsoft.Extensions.Configuration | 10.0.16 | MIT | expression |
| Microsoft.Extensions.Configuration.Abstractions | 10.0.16 | MIT | expression |
| Microsoft.Extensions.Configuration.Binder | 10.0.16 | MIT | expression |
| Microsoft.Extensions.Configuration.CommandLine | 10.0.16 | MIT | expression |
| Microsoft.Extensions.Configuration.EnvironmentVariables | 10.0.16 | MIT | expression |
| Microsoft.Extensions.Configuration.FileExtensions | 10.0.16 | MIT | expression |
| Microsoft.Extensions.Configuration.Json | 10.0.16 | MIT | expression |
| Microsoft.Extensions.Configuration.UserSecrets | 10.0.16 | MIT | expression |
| Microsoft.Extensions.DependencyInjection | 10.0.16 | MIT | expression |
| Microsoft.Extensions.DependencyInjection.Abstractions | 10.0.16 | MIT | expression |
| Microsoft.Extensions.DependencyModel | 10.0.16 | MIT | expression |
| Microsoft.Extensions.Diagnostics | 10.0.16 | MIT | expression |
| Microsoft.Extensions.Diagnostics.Abstractions | 10.0.16 | MIT | expression |
| Microsoft.Extensions.FileProviders.Abstractions | 10.0.16 | MIT | expression |
| Microsoft.Extensions.FileProviders.Physical | 10.0.16 | MIT | expression |
| Microsoft.Extensions.FileSystemGlobbing | 10.0.16 | MIT | expression |
| Microsoft.Extensions.Hosting | 10.0.16 | MIT | expression |
| Microsoft.Extensions.Hosting.Abstractions | 10.0.16 | MIT | expression |
| Microsoft.Extensions.Logging | 10.0.16 | MIT | expression |
| Microsoft.Extensions.Logging | 8.0.1 | MIT | expression |
| Microsoft.Extensions.Logging.Abstractions | 10.0.16 | MIT | expression |
| Microsoft.Extensions.Logging.Configuration | 10.0.16 | MIT | expression |
| Microsoft.Extensions.Logging.Console | 10.0.16 | MIT | expression |
| Microsoft.Extensions.Logging.Debug | 10.0.16 | MIT | expression |
| Microsoft.Extensions.Logging.EventLog | 10.0.16 | MIT | expression |
| Microsoft.Extensions.Logging.EventSource | 10.0.16 | MIT | expression |
| Microsoft.Extensions.Options | 10.0.16 | MIT | expression |
| Microsoft.Extensions.Options | 8.0.2 | MIT | expression |
| Microsoft.Extensions.Options.ConfigurationExtensions | 10.0.16 | MIT | expression |
| Microsoft.Extensions.Options.ConfigurationExtensions | 8.0.0 | MIT | expression |
| Microsoft.Extensions.Primitives | 10.0.16 | MIT | expression |
| Microsoft.NET.Test.Sdk | 17.14.1 | MIT | expression |
| Microsoft.NETCore.Platforms | 1.1.0 | MIT | licenseUrl: http://go.microsoft.com/fwlink/?LinkId=329770 |
| Microsoft.OpenApi | 2.13.0 | MIT | expression |
| Microsoft.TestPlatform.ObjectModel | 17.14.1 | MIT | expression |
| Microsoft.TestPlatform.TestHost | 17.14.1 | MIT | expression |
| Microsoft.VisualStudio.SolutionPersistence | 1.0.52 | MIT | expression |
| Mono.TextTemplating | 3.0.0 | MIT | expression |
| NETStandard.Library | 2.0.0 | MIT | licenseUrl: https://github.com/dotnet/standard/blob/master/LICENSE.TXT |
| Newtonsoft.Json | 13.0.3 | MIT | expression |
| Newtonsoft.Json | 13.0.4 | MIT | expression |
| Npgsql | 10.0.4 | PostgreSQL | expression |
| Npgsql.EntityFrameworkCore.PostgreSQL | 10.0.4 | PostgreSQL | expression |
| SharpZipLib | 1.4.2 | MIT | expression |
| SQLitePCLRaw.bundle_e_sqlite3 | 2.1.14 | Apache-2.0 | expression |
| SQLitePCLRaw.core | 2.1.14 | Apache-2.0 | expression |
| SQLitePCLRaw.lib.e_sqlite3 | 2.1.14 | Apache-2.0 | expression |
| SQLitePCLRaw.provider.e_sqlite3 | 2.1.14 | Apache-2.0 | expression |
| SSH.NET | 2026.0.0 | MIT | expression |
| System.CodeDom | 6.0.0 | MIT | expression |
| System.Composition | 9.0.0 | MIT | expression |
| System.Composition.AttributedModel | 9.0.0 | MIT | expression |
| System.Composition.Convention | 9.0.0 | MIT | expression |
| System.Composition.Hosting | 9.0.0 | MIT | expression |
| System.Composition.Runtime | 9.0.0 | MIT | expression |
| System.Composition.TypedParts | 9.0.0 | MIT | expression |
| System.Diagnostics.EventLog | 10.0.16 | MIT | expression |
| Testcontainers | 4.17.0 | MIT | expression |
| Testcontainers.PostgreSql | 4.17.0 | MIT | expression |
| xunit | 2.9.3 | Apache-2.0 | expression |
| xunit.abstractions | 2.0.3 | Apache-2.0 | licenseUrl: https://raw.githubusercontent.com/xunit/xunit/master/license.txt |
| xunit.analyzers | 1.18.0 | Apache-2.0 | expression |
| xunit.assert | 2.9.3 | Apache-2.0 | expression |
| xunit.core | 2.9.3 | Apache-2.0 | expression |
| xunit.extensibility.core | 2.9.3 | Apache-2.0 | expression |
| xunit.extensibility.execution | 2.9.3 | Apache-2.0 | expression |
| xunit.runner.visualstudio | 3.1.4 | Apache-2.0 | expression |
