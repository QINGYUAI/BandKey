# 界面克制质感优化设计（ima 设计资料落地）

- 日期：2026-12-23
- 状态：已确认（用户选择：两端一起、克制质感）
- 范围：Android Compose 界面与 Windows 托盘 WinForms 自绘界面；不改业务逻辑与协议
- 依据：ima 个人知识库《抖音收藏-前端页面设计效果与动效总结-20261223》《设计前端灵感》
  《动效灵感词表》——核心结论是“设计系统先行，微交互克制，动效只走 transform/opacity
  并尊重系统减少动效设置”

## 1. 目标

在现有扁平三主题（晨雾、夜航、蓝图）基础上补齐设计系统 token，并加入四类克制的微交互，
让界面更有层次和质感，不改变信息架构、文案和操作路径。

- **设计系统先行**：圆角、间距、动效时长/弹性、追光半径与强度收敛为命名 token。
- **卡片追光**：Windows 鼠标在卡片/按钮上移动时柔和追光；Android 在可点击卡片与主按钮
  按压处出现径向光晕并缓慢淡出。
- **流体高亮**：Android 底部导航与分段控件改为单一高亮胶囊，弹性滑动并带轻微拉伸回弹。
- **错落浮现**：主要页面内容块首次出现时按 45ms 递进错峰淡入上浮。
- **磁吸按钮**：Windows 操作按钮/常规按钮的图标与文字随光标轻微偏移并回弹。
- **材质层级**：卡片顶部加一条向两端渐隐的高光细线，底部导航加柔和描边渐变。

## 2. 非目标

- 不引入模糊玻璃/3D/透视轮播等重效果；不改变配色体系与三主题切换。
- 不改变任何文字、按钮布局、点击热区、可访问名称与预览截图构图。
- 不改 Android 与 Windows 的功能逻辑、协议和测试脚本。

## 3. 约束

- 动效必须遵循系统“减少动效”：Windows `TechMotion.Enabled`（`SPI_GETCLIENTAREAANIMATION`），
  Android `motionAllowed()`（`ANIMATOR_DURATION_SCALE`）；关闭时直接跳到终态。
- 动画只改透明度、平移、缩放；不改变控件尺寸与布局。
- 追光/磁吸只在指针/按压交互期间运行定时器，空闲时零开销。
- 共享绘制逻辑放在 `TechDraw` / `BkMotion` 中，避免各控件重复实现。

## 4. 方案

### Windows（`windows/BandKeyTray`）

- `TechTokens`：`RadiusWindow/Card/Button/Field/Plate`、`Space*`、`HoverRadius=150`、
  `SpotlightAlpha`（晨雾 22 / 深色主题 30）、`MagnetMaxX=2.5`、`MagnetMaxY=1.6`、
  `HairlineAlpha`。
- `TechDraw.DrawTopHairline`：裁剪到圆角路径，在顶部画 1.5px 横向渐隐细线。
- `TechDraw.DrawSpotlight`：裁剪到圆角路径，用 `PathGradientBrush` 画径向光晕。
- `TechHoverSpotlight`：挂在控件根上，递归订阅自身与子控件的 `MouseMove/MouseLeave`，
  以 15ms 定时器缓动光晕强度与位置（拖尾跟随），离开时淡出并停表；
  `TechCard` 在 `OnPaintBackground` 与 `OnPaint` 都绘制，保证透明子控件区域也显示光晕。
- `TechCard`/`TechReadyCard`：顶部高光细线 + 追光；`TechActionButton`/`TechButton`：追光 +
  磁吸偏移（图标/文字/箭头平移，不同时移动背景），沿用既有动画定时器。
- `TechForm` 窗体圆角使用 token；保留既有 210ms 上浮淡入。

### Android（`android/.../TechComponents.kt`、`MainActivity.kt`）

- `BkRadius` / `BkSpace` / `BkMotion`（时长、EaseOut 曲线、弹性参数、错落间隔）。
- `TechCard`：圆角/边框使用 token，增加顶部高光细线（`drawWithContent` 或 `drawBehind`
  绘制水平渐隐线）与 `Modifier.techSpotlight` 按压径向光晕。
- `PrimaryAction`：按压处追加 `techSpotlight` 光晕，保留既有按压缩放。
- `SegmentedControl`、`BottomNav`：单一高亮胶囊通过 `Animatable` 位置弹性滑动，
  切换瞬间 `scaleX` 拉伸到约 1.12 后回弹；内容颜色仍由 `animateColorAsState` 过渡；
  `BottomNav` 外层描边改为上下渐隐的细线。
- `RevealIn(index)`：首次组合时延迟 `index * 45ms` 后以 EaseOut 曲线完成 320ms 的
  alpha 0→1 与 `translationY 14dp→0`；用于解锁主页（标题区、电脑卡、状态清单、NFC 磁贴）、
  NFC 解锁主页（标题区、表盘、状态清单）与设备页主卡片。

## 5. 文档

`docs/design/README.md` 增加本次落地记录；不修改历史设计与验收图。
