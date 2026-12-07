# 芯铸 嵌入式工具箱（EmbedForge）

一个用 **C# / WPF (.NET 9)** 编写的嵌入式开发常用工具集：串口调试助手、STC 51 单片机烧录、STM32 串口烧录（可选 ST-Link），以及一组常用计算/转换小工具。界面为简体中文，支持深色/浅色主题。

> ⚠️ **测试状态**：所有烧录协议都已通过**模拟单片机**的自动化测试（见 `tests/`），但**尚未在真实硬件上验证**。首次使用请准备一块可以随意擦写的开发板，并在日志中观察过程；遇到问题可勾选“显示收发数据包”后排查。

## 功能

### 串口调试
- 串口、波特率（可手输任意值）、数据位、校验位、停止位、流控；DTR / RTS 手动控制
- 接收：文本 / HEX 显示，时间戳，GBK / UTF-8 / ASCII / Big5 等编码，按换行或空闲超时分包，显示发送回显
- 发送：文本 / HEX，`\r \n \t \xHH` 转义，追加换行（\r\n、\n、\r），**自动追加校验**（CRC16 Modbus 高/低在前、CRC16 CCITT、CRC8、CRC32、累加和、异或）
- 定时发送、快捷命令列表（可勾选后循环发送）、发送历史
- 收发字节计数、暂停显示、复制、保存日志；接收区使用虚拟化列表，长时间大量数据也不卡顿
- 自动检测 USB 串口被拔出

### STC 单片机烧录（协议参考 [stcgal](https://github.com/grigorig/stcgal)）
- 支持协议：STC89/90（新旧 BSL）、STC12x052、STC12x52/56、STC10/11/12、STC15、STC8A/8F、STC8H/8A8K-D4、STC8G/8H1K
- 自动识别型号（内置 stcgal 的 1140 个型号数据库），显示频率、BSL 版本、Flash/EEPROM 容量、UID
- 握手波特率 / 下载波特率可调；STC15/STC8 可设置 **IRC 内部时钟校准频率**
- 冷启动提示、可选 DTR/RTS 自动断电复位、循环下载（批量烧录）、擦除、读取信息
- 支持 .hex / .bin，可拖放文件；下载前自动重新读取文件
- 暂不支持：早期 STC15x10x（stc15a 协议）、STC32（MCS-251）；芯片配置选项（看门狗、复位脚等）保持芯片原值，不在界面中修改

### STM32 烧录
- **串口 ISP**：芯片内置 System Bootloader（ST 应用笔记 AN3155，流程参考 stm32flash）
  - GET / GET VERSION / GET ID、READ、WRITE、ERASE（0x43）与 EXTENDED ERASE（0x44，按页或全片）、GO、解除读/写保护
  - 按页擦除（只擦程序占用的页）/ 全片擦除 / 不擦除；写入后校验；读出 Flash 保存为 .bin 或 .hex
  - 可用 DTR/RTS 自动控制 BOOT0 与 NRST（常见 CH340 一键下载电路），极性可配
  - 内置 F0/F1/F2/F3/F4/F7/G0/G4/L0/L1/L4/H7 等常见型号的 Flash 参数
- **ST-Link (SWD)**：自动检测并调用已安装的 STM32CubeProgrammer CLI / OpenOCD / st-flash；未安装时显示安装指引

### 工具箱
| 工具 | 说明 |
|---|---|
| 进制 / 文本转换 | 文本 ↔ HEX（多种编码）、复制为 C 数组；整数进制换算，8/16/32/64 位补码，按位翻转 |
| CRC / 校验计算 | 17 种常用 CRC（CRC8/16/32 各变种）+ 累加和、LRC、异或，一次全部算出；自定义 CRC 参数 |
| HEX 文件工具 | 查看 Intel HEX / BIN 内容与地址段，HEX ↔ BIN 互转，计算镜像 CRC32 |
| 浮点数转换 | float/double ↔ IEEE754，ABCD/DCBA/BADC/CDAB 四种字节序 |
| 51 波特率/定时器 | 定时器1 方式2、8052 定时器2、STC 16 位重装等模式，显示误差并生成 `UartInit()` 代码；定时器初值 |
| 电阻计算 | 四环/五环色环电阻读数，LED 限流电阻（E24 取值与功耗） |
| ASCII 码表 | 0~127 字符、控制码说明，可搜索 |
| Modbus RTU | 生成 01/02/03/04/05/06/0F/10 请求帧（自动 CRC），解析请求/响应/异常帧 |

## 构建与运行

需要 Windows 10/11 与 [.NET 9 SDK](https://dotnet.microsoft.com/download)（或更高版本）。

```powershell
cd D:\WorkSpace\WPF\EmbedForge
dotnet build EmbedForge.slnx -c Release
# 运行程序
.\src\EmbedForge\bin\Release\net9.0-windows\EmbedForge.exe
# 运行协议单元测试（不需要硬件）
dotnet run --project tests\EmbedForge.Tests -c Release
# 界面冒烟测试（不弹出窗口，只检查所有页面能否正常加载）
dotnet run --project tests\EmbedForge.UiSmoke -c Release
```

也可以直接用 Visual Studio 2022（17.13+）打开 `EmbedForge.slnx`。

发布为单文件：

```powershell
dotnet publish src\EmbedForge -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish
```

## 项目结构

```
EmbedForge.slnx
src/
  EmbedForge.Core/        与界面无关的核心库（net9.0，可单元测试）
    Transport/            ISerialLink 串口抽象与 SerialPort 实现
    Stc/                  STC ISP 协议、型号数据库（由 tools/gen_stc_models.py 从 stcgal 生成）
    Stm32/                AN3155 自举协议、芯片参数表、烧录流程
    External/             ST-Link 外部工具检测与命令行
    Hex/                  Intel HEX 解析/生成
    Checksums/            CRC 与校验和
    Serial/               串口助手的编码、发送构造、接收分帧
    Tools/                各种计算工具的算法
  EmbedForge/             WPF 界面（net9.0-windows）
    Views/                串口调试、STC、STM32、工具箱、关于
    Themes/               深色/浅色主题与控件样式
tests/
  EmbedForge.Tests/       控制台测试程序：用模拟的 STC89/12/15/8 与 STM32F103 验证协议状态机
  EmbedForge.UiSmoke/     界面冒烟测试：不显示窗口，实例化所有页面检查 XAML 与资源
tools/
  gen_stc_models.py       从 stcgal 的 models.py 生成 C# 型号表
  make_icon.py            生成程序图标
```

## 接线提示

**STC**：USB-TTL 模块 TXD → 单片机 P3.0 (RXD)，RXD → P3.1 (TXD)，共地。点击“下载”后**给单片机断电再上电**。

**STM32 串口 ISP**：USB-TTL TXD → PA10 (USART1_RX)，RXD → PA9 (USART1_TX)，共地；BOOT0 接高电平后复位进入自举模式（或使用一键下载电路自动控制）。下载完成后 BOOT0 接回低电平再复位运行。

## 配置文件

设置保存在 `%AppData%\EmbedForge\settings.json`。

## 致谢与许可

- [stcgal](https://github.com/grigorig/stcgal)（MIT）：STC 协议与型号数据库。本项目的 STC 协议为参照 stcgal 的 C# 重写，型号数据由脚本从 stcgal 生成。
- [stm32flash](https://sourceforge.net/projects/stm32flash/)（GPL-2.0）：参考其公开的协议流程与芯片参数，未复制源代码。
- ST 应用笔记 AN3155、AN2606。

## 开源许可证

本项目的原创程序代码采用 [GNU 通用公共许可证第 3 版](LICENSE)，仅适用第 3 版，SPDX 标识为 `GPL-3.0-only`。

第三方代码、数据和文档继续适用各自的条款。STC 型号数据来源见上文「致谢与许可」。
