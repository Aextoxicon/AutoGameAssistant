# AutoGameAssistant

基于 Windows 截图 OCR 的本地游戏自动化框架。模型只在编译期参与，运行期执行确定性 IR 或页面动作 plan。

## 环境

- Windows 10/11 x64
- .NET 10 SDK
- Visual Studio 2022+，包含 C++/WinRT 工作负载

## 构建

```powershell
build-aot.bat
# 指定日期版本（YYMMdd）
build-aot.bat 261130
```

版本号使用 `YYMMdd`，例如 `261130`。推送 `v261130` 标签会触发 GitHub Actions 构建并发布 Release；也可在 Actions 中手动运行并指定版本号。

产物在 `dist/`，包含 `aga.exe`、`wgc_capture.dll` 和 `version.txt`。

## 使用

```powershell
# MCP 服务
dist\aga.exe --mcp

# 执行页面动作 plan
dist\aga.exe run-plan config\asphalt.daily-reward.plan.json

# 查看帮助
dist\aga.exe --help
```

## 测试

```powershell
dotnet test AutoGameAssistant.sln
```

## 目录

- `src/`：C# NativeAOT 主程序
- `native/wgc_capture/`：C++ WGC 捕获 DLL
- `config/`：模板与页面动作 plan
- `skills/`：harness 使用手册
- `tests/`：自动化测试
