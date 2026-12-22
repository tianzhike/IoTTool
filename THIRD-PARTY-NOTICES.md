# 第三方组件许可说明

本项目使用以下 NuGet 第三方组件。各组件继续受其自身许可条款约束；项目根目录的 MIT 许可不会替代或修改这些条款。重新分发应用或组件时，请同时遵守各 NuGet 包内附带的许可文件和声明。

| 组件 | 版本 | 许可 | 项目及许可来源 |
| --- | --- | --- | --- |
| IoTClient | 1.0.48 | MIT | [项目源码](https://github.com/zhaopeiym/IoTClient) · [MIT 许可文本](https://licenses.nuget.org/MIT) |
| MQTTnet | 4.3.7.1207 | MIT | [项目源码](https://github.com/dotnet/MQTTnet) · [MIT 许可文本](https://licenses.nuget.org/MIT) |
| System.IO.Ports | 10.0.9 | MIT | [dotnet/runtime](https://github.com/dotnet/runtime) · [MIT 许可文本](https://licenses.nuget.org/MIT) |

`System.IO.Ports` 还解析出版本为 10.0.9 的平台运行时 NuGet 包（`runtime.*.System.IO.Ports`）；这些包的 NuGet 元数据也标注为 MIT。项目面向 Windows，具体还原的运行时资源会受构建环境影响。

直接依赖版本和完整解析结果以 `src/IoTWorkbench.App/IoTWorkbench.App.csproj` 及 NuGet 还原结果为准。可运行以下命令查看传递依赖：

```powershell
dotnet list src/IoTWorkbench.App/IoTWorkbench.App.csproj package --include-transitive
```
