# IoT 联调中心

一个基于 .NET 8 和 WPF 的 Windows 桌面工具，用于设备连接、协议调试、报文查看和设备模拟。

![IoT 联调中心软件界面](docs/images/iot-workbench.png)

## 功能

- Modbus TCP、Modbus RTU、Modbus RTU over TCP 连接及点位读写。
- Siemens S7、Mitsubishi MC、Omron FINS、Allen-Bradley PLC 连接及点位读写（Allen-Bradley 客户端在 IoTClient 中标注为 Beta）。
- MQTT Broker 连接、订阅和发布。
- 设备配置、点位配置、网络设备查询、报文收发和内置模拟设备。

具体设备型号、PLC 地址语法和功能码支持取决于设备及 IoTClient 所支持的协议实现。真实硬件连接需要相应 PLC、串口或网络设备；模拟设备用于本地界面演示。请先在非生产环境验证读写操作。

## 环境要求

- Windows 10 或 Windows 11。
- .NET 8 SDK。

## 运行

在仓库根目录执行：

```powershell
dotnet run --project src/IoTWorkbench.App/IoTWorkbench.App.csproj
```

构建：

```powershell
dotnet build IoTWorkbench.slnx
```

首次启动时，程序会在应用程序运行目录读配置；没有配置文件时加载内置演示设备。设备配置文件名为 `devices.json`。请勿把包含真实网络拓扑、账号或现场参数的配置提交到公共仓库。

## 第三方库

项目使用以下 NuGet 库：

| 库 | 版本 | 用途 | NuGet 地址 | 源码地址 |
| --- | --- | --- | --- | --- |
| IoTClient | 1.0.48 | Modbus、PLC 等工业协议通信 | [NuGet](https://www.nuget.org/packages/IoTClient/1.0.48) | [GitHub](https://github.com/zhaopeiym/IoTClient) |
| MQTTnet | 4.3.7.1207 | MQTT 客户端连接、订阅和发布 | [NuGet](https://www.nuget.org/packages/MQTTnet/4.3.7.1207) | [GitHub](https://github.com/dotnet/MQTTnet) |
| System.IO.Ports | 10.0.9 | 串口及 RS485 通信支持 | [NuGet](https://www.nuget.org/packages/System.IO.Ports/10.0.9) | [GitHub](https://github.com/dotnet/runtime) |

第三方库的许可信息见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。项目自身采用 MIT License，见 [LICENSE](LICENSE)。

## 贡献

欢迎提交 issue 和 pull request。提交代码前请确认新增代码及资源有权公开，并为新增第三方依赖补充许可说明。
