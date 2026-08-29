# ToolKitHMI 项目长期记忆

## 项目命名（2026-08-29 起）

工程已由 **ToolKitHMI** 改名为 **Allinone**。

- 主项目目录：`Allinone/`，项目文件 `Allinone/Allinone.csproj`
- 测试项目：`Allinone.Tests/Allinone.Tests.csproj`
- 解决方案：`Allinone.sln`
- 命名空间根：`Allinone` / `Allinone.Tests`
- 改名分析文档：`docs/Rename-To-Allinone.md`
- **仓库根目录仍是 `D:\ZZZ\ToolKitHMI`**（会话占用未改，可手动改）

## 常用命令（改名后）

```powershell
dotnet build Allinone/Allinone.csproj                                  # 主项目
dotnet build Allinone.Tests/Allinone.Tests.csproj                      # 编译+自动跑测试
dotnet build Allinone.Tests/Allinone.Tests.csproj -p:RunTestsOnBuild=false  # 仅编译
dotnet test Allinone.Tests/Allinone.Tests.csproj --filter "FullyQualifiedName~Xxx"
./publish.ps1 -Version 1.3.0                                           # 产物为 Allinone.exe
```

## 改名/重命名时必须额外检查的隐藏绑定

1. `Allinone/App.config` —— 自定义配置节 `type="..., 程序集名"`，漏改运行时抛 `ConfigurationErrorsException`
2. `Allinone/ViewModels/SidebarViewModel.cs` —— 8 处 `/Allinone;component/Assets/*.png` pack URI
3. `Allinone.Tests/Services/UdsIso14229ComplianceTests.cs` —— 硬编码 `"Allinone.sln"` 定位仓库根
4. `Allinone.Tests/Services/AppConfigUds*Tests.cs` —— `FindRepositoryFile("Allinone", "App.config")`
5. `Allinone/app.manifest` —— `assemblyIdentity name`
6. csproj 的 `AssemblyTitle/Product/Company/Copyright/AssemblyName/RootNamespace`

## Windows 环境坑

- 顶层项目目录常被 IDE 文件监听句柄占用，`mv A B` 报 `Permission denied`；子目录改名正常。
  绕法：`mkdir B && mv A/* B/ && rmdir A`
- 全仓编码约定 UTF-8 无 BOM，批量改写脚本需保留原 BOM 与 CRLF。
- `TestResources/**/*.c`、`*.h` 为 GBK 编码，非 UTF-8 解码需跳过。
- `publish/v1.1.0~v1.2.1` 为历史发布产物（`ToolKitHMI.exe`），不随改名修改。
