# CrystalIME

极轻量的 Windows 10/11 **纯中文双态「水晶通透方砖」**输入法与大小写屏幕中央 HUD 工具。

- 单文件约 **70 KB**，基于系统自带 `.NET Framework 4.x` 编译，**零第三方依赖**
- 每次弹出**同时显示「中/英」与「大写/小写」**，100% 纯中文提示，告别盲打误输
- 纯事件驱动键盘钩子 + 动画结束即停表，**闲时 CPU 占用 0%**

---

## 核心特性

- **双态同显、纯中文设计**：
  - 上半区居中大字标：**`中`**（天青 `#38BDF8`） / **`英`**（翠绿 `#34D399`）
  - 下半区内嵌圆角微胶囊：**`小写`**（克制半透微胶囊） / **`大写`**（琥珀暖金高亮胶囊 + 矢量小上箭头，中文模式下误开大写也能一眼察觉）
- **实时透底磨砂水晶质感**：
  - 弹出瞬间抓取屏幕中心区域执行 3 遍高速盒式模糊 + 饱和度微提，根据背景亮度**自动切换深色烟晶 / 浅色乳白水晶主题**
  - SDF 浮点高斯双层缓存软阴影（白底/深底均无阶梯环）+ `TextureBrush` 抗锯齿圆角遮罩
  - 双层镜面折光玻璃边 + 顶部/底部折射高光 + 28° 斜向玻璃流光扫掠
- **零打扰与极致轻量**：
  - 分层置顶窗口（`WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE`）：**点击穿透、永不抢焦点、不进任务栏 / Alt+Tab**
  - 多显示器自动跟随当前前台窗口所在屏幕居中，支持 Per-Monitor DPI V2 缩放
  - 仅在弹出动效期间启用 `16ms` 定时器，淡出后立即 `SW_HIDE` 并停表释放背景图
- **广泛兼容**：
  - 支持独立 `Shift`、`Ctrl+Space`、`Win+Space`、`Alt+Shift`、`Ctrl+Shift` 与 `CapsLock`
  - 兼容搜狗输入法、微软拼音、微信输入法、小狼毫（Rime）及纯英文键盘布局
  - 内置 `55ms` 初查 + 同态时 `+90ms` 单次复查，适配部分输入法状态切换延迟
- **配置热重载与托盘菜单**：
  - 首次运行自动生成带中文注释的 `config.ini`，修改保存后约 `250ms` **自动热生效，无需重启**
  - 右键托盘图标支持：四态组合一键测试、主题切换、按 CapsLock 时弹出开关、开机自启动、打开/重载配置

---

## 快速使用

1. 前往 [Releases](https://github.com/lixuefeng613/CrystalIME/releases) 下载最新 `CrystalIME.exe`。
2. 放到任意目录双击运行即可（静默常驻右下角系统托盘）。
3. 直接按 `Shift`、`Ctrl+Space`、`Win+Space` 或 `CapsLock` 即可在屏幕正中央看到提示。
4. 如需自定义外观，右键托盘图标 → **打开配置文件**，编辑 `config.ini` 并保存即可即时生效。

> 系统要求：Windows 10 / 11（64 位），自带 `.NET Framework 4.x`，无需安装额外运行库。

---

## 配置项说明（`config.ini`）

配置文件采用 UTF-8 无 BOM 编码，位于 `CrystalIME.exe` 同目录，节名为 `[Settings]`：

| 配置项 | 默认值 | 范围/选项 | 说明 |
| --- | --- | --- | --- |
| `Theme` | `auto` | `auto` / `dark` / `light` | 主题：自动适应背景 / 深色水晶 / 浅色水晶 |
| `GlassOpacity` | `0.36` | `0.15` ~ `0.85` | 玻璃底色浓度（越小越通透） |
| `BlurRadius` | `14` | `4` ~ `30` | 实时透底磨砂模糊半径 |
| `Scale` | `1.0` | `0.6` ~ `2.0` | 整体缩放倍率 |
| `TileSize` | `114` | `72` ~ `180` | 水晶方砖基准边长（逻辑像素） |
| `CornerRadius` | `28` | `8` ~ `50` | 方砖圆角半径 |
| `DurationMs` | `800` | `300` ~ `3000` | 稳态停留时长（毫秒） |
| `OffsetY` | `0` | `-400` ~ `400` | 垂直偏移（负值上移，正值下移） |
| `ShowCapsLock` | `true` | `true` / `false` | 按 `CapsLock` 时是否弹出提示 |
| `EnableSheen` | `true` | `true` / `false` | 是否启用斜向玻璃流光扫掠 |
| `EnableBlur` | `true` | `true` / `false` | 是否启用实时透底模糊 |
| `ChineseText` | `中` | 字符串 | 中文状态主字标 |
| `EnglishText` | `英` | 字符串 | 英文状态主字标 |
| `CapsOnText` | `大写` | 字符串 | 大写开启胶囊文案 |
| `CapsOffText` | `小写` | 字符串 | 大写关闭胶囊文案 |
| `ChineseColor` | `#38BDF8` | Hex 颜色 | 中文状态主题色 |
| `EnglishColor` | `#34D399` | Hex 颜色 | 英文状态主题色 |
| `CapsOnColor` | `#FBBF24` | Hex 颜色 | 大写开启胶囊强调色 |
| `CapsOffColor` | `#94A3B8` | Hex 颜色 | 小写辅助色 |

---

## 从源码编译

无需安装 Visual Studio 或 .NET SDK，直接使用 Windows 自带的 `.NET Framework 4.x` 编译器（`csc.exe`）：

```powershell
pwsh -NoProfile -File .\build.ps1
```

编译产物位于 `bin\CrystalIME.exe`。

### 命令行预览参数

```powershell
.\bin\CrystalIME.exe --test-zh        # 预览：中文 · 小写
.\bin\CrystalIME.exe --test-en        # 预览：英文 · 小写
.\bin\CrystalIME.exe --test-zh-caps   # 预览：中文 · 大写
.\bin\CrystalIME.exe --test-en-caps   # 预览：英文 · 大写
```

---

## 目录结构

```text
CrystalIME/
├── build.ps1                 # 调用系统自带 csc.exe 一键编译脚本
├── src/
│   ├── Program.cs            # 入口、单实例互斥体、事件延迟复查调度
│   ├── Models.cs             # HudSnapshot 双态快照与 AppConfig 配置模型
│   ├── ConfigManager.cs      # config.ini 读写、钳制与热重载监听
│   ├── ImeDetector.cs        # 键盘布局 / IME 转换状态 / CapsLock 查询
│   ├── KeyboardHook.cs       # 纯事件驱动 WH_KEYBOARD_LL 低级键盘钩子
│   ├── NativeMethods.cs      # Win32 DPI / 分层窗口 / GDI / 多屏 P/Invoke
│   ├── GlassBlur.cs          # 实时透底抓取、高速盒式模糊与 SDF 软阴影
│   ├── CrystalTileHud.cs     # 水晶通透方砖分层渲染与 60fps 动效调度
│   └── TrayController.cs     # 动态托盘图标、中文菜单与开机自启
└── .github/workflows/
    └── release.yml           # 推送 v* 标签时自动编译并发布 Release
```

---

## 开源协议

基于 [MIT License](LICENSE) 开源。
