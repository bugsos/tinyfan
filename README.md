# TinyFan — 轻量一体式风扇与灯效控制工具（纯 C# WPF · 零奥创依赖）

面向 **ASUS ROG STRIX Z690-A GAMING WIFI D4** + **芝奇皇家戟 DDR4** + **影驰 RTX 4080 SUPER** 打造的纯 C#（.NET Framework 4.8 WPF）便携单文件整机控制工具。集**硬件级 EQ 极安静双模风扇**、**10Hz 流畅加减速**、**全机 RGB 灯效控制**与 **Windows 后台服务**于一体，零 Rust、零奥创服务、零第三方不安全驱动，开箱即用。

## 界面预览

### 风扇调节（EQ 极安静双模 · 10Hz 流畅加减速）
![风扇调节界面](docs/screenshots/fan-control.png)

### 灯效控制（全设备同步 · 彩虹流光）
![全设备同步灯效](docs/screenshots/rgb-sync.png)

### 分区独立控制（显卡直控 / 5V 同步线切换）
![显卡独立灯效控制](docs/screenshots/rgb-gpu.png)

## 下载使用（win32-x86-64）

前往 [Releases](https://github.com/bugsos/tinyfan/releases) 下载 `TinyFan-v1.0.0-win32-x86_64.zip`（或单文件 `TinyFan-v1.0.0-win32-x86_64.exe`），解压后以管理员身份运行即可（风扇与内存 SMBus 需先安装开源 WHQL 签名驱动 [PawnIO](https://pawnio.eu/)）。

## 核心功能

### 1. 风扇调节（NCT6798D · PawnIO `LpcIO.bin` + `IntelMSR.bin`）
- **EQ 极安静双模**：PWM 锁定 21% + DC 降压调速（CPU 风扇可下探至 343–528 RPM）。
- **10Hz 硬件级流畅加减速**：7 档细颗粒硬件步进预设（`极流畅 12s` → `立即 0s`），固定转速模式自动关闭步进限速以实现立即响应。
- **7 路全接口监控与交互曲线**：4 点防卡死级联拖动、原机/安静/标准/加速一键预设、实时 CPU%/温度/转速/内存折线监控。

### 2. 灯效控制（三路硬件直通 · 零奥创依赖）
- **主板与 3 路 5V ARGB**：Windows 原生 USB HID 直通 `0B05:19AF`（`AULA3-AR32`），零驱动支持板载灯区、12V RGB 与 3 路 5V ARGB Gen 2 接口。
- **4× 芝奇皇家戟 DDR4 内存**：复用本机 WHQL 签名 **PawnIO** + 内嵌官方 `SmbusI801.bin`（0.2.12）直通 Intel SMBus ENE RGB 控制器（32 颗独立 LED）。
- **影驰 RTX 4080 SUPER 显卡**：原生 `nvapi64.dll` I2C V2（`0x50`）直控，支持独立灯效与「跟随主板 5V 同步线」一键切换。
- **8 种灯效模式**：常亮、呼吸、彩虹流光、色彩循环、彗星拖尾、星夜闪烁、随 CPU 温度变色、一键关灯；硬件原生模式退出软件后持续生效，后台 0 占用。

#### 主板灯效排查

打开「灯效控制」，在「主板与 ARGB」卡片确认固件版本。选择「常亮」和一个亮色即可试灯。「已连接」表示 USB 通信正常，软件无法检测灯珠是否实际发光。

本机 `AULA3-AR32-0309` 的板载灯和 12V RGB 使用灯组 0，三个 5V 接口共用灯组 1。首次应用时读取灯组分配，之后按组写入并回读模式。三个接口可以分别设置颜色。需要同时运行不同动画时，TinyFan 自动对共享灯组逐灯直控。

如果硬件灯效没有响应，可在卡片上点「软件直控」，并在各 ARGB 分区设置灯珠数量。再次点击「直控已开」可切回硬件模式。直控动画与随温变色需要 TinyFan 保持运行，`--apply` 退出后无法持续刷新。普通调色不写入主板闪存，存在直控分区时「应用并固化」也会跳过主板闪存。

如果板载灯和风扇灯始终不亮，多半是 BIOS 的 **Advanced → Onboard Devices Configuration → LED lighting → When system is in working state** 被设成了 **Aura Off** 或 **Stealth Mode**。此时灯控芯片照常响应 USB 指令，但灯区不供电。TinyFan 启动时会读取这一项，卡片显示「BIOS 已关灯」时可点「开启主板灯」，重启后生效。

这与奥创的做法相同：奥创把这一项注册为 ATK 项 `0x13060040`（RGB LED S0 Switch），其 BIOS 内嵌模块读写 UEFI 变量 `SetupLedData`（GUID `EC87D643-EBA4-4BB5-A1E5-3F3E36B20DA9`）的第 4 字节：0 = All On，1 = Stealth Mode，2 = Aura Only，3 = Aura Off。TinyFan 只改这一个字节，Aura Off 改为 All On，Stealth Mode 改为 Aura Only。关机和睡眠灯效有单独的设置，见[华硕 ROG STRIX Z690 系列 BIOS 手册第 69 页](https://dlcdnets.asus.com/pub/ASUS/mb/LGA1700/ROG_STRIX_Z690-E_GAMING_WIFI/E19568_ROG_STRIX_Z690_SERIES_BIOS_Manual_EM_WEB.pdf#page=69)。

### 3. 开箱即用与后台服务
- **修改即永久生效**：风扇曲线、加减速与全部灯效调节松手即写入硬件闪存与 [tinyfan.json](dist/tinyfan.json)，无需手动点保存或固化（支持 `Ctrl+Z` 撤销）。
- **Windows 后台服务**：顶栏点「安装为服务」可注册原生 Windows 服务 `TinyFanService`（`TinyFan.exe --service`），开机免登录自动应用风扇与灯效、休眠唤醒自动恢复、无窗口时 0% 后台占用；再次打开界面通过本机命名管道毫秒级秒连。
- **全并行极速读写**：PawnIO SMBus 切换为 `ALWAYSBUSY`（消除 15.6ms/次系统节拍等待）、全 7 路风扇单次突发读取、主板 Aura / 皇家戟内存 / 影驰显卡三路总线并行连接与写入。

## 一键构建（无需安装任何 SDK）

```cmd
build.cmd
```

输出单文件 [dist\TinyFan.exe](dist/TinyFan.exe) 与便携配置 [dist\tinyfan.json](dist/tinyfan.json)。
