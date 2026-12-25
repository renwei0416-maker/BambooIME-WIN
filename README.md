# 苍竹输入法 / BambooIME（Windows）

> **Android 版仓库：** [https://github.com/renwei0416-maker/BambooIME](https://github.com/renwei0416-maker/BambooIME)

Windows 中文输入法。以小狼毫（Rime for Windows / Weasel）0.18.0 为内核继续开发，预装万象拼音基础版，并自带一个独立的设置中心：方案管理（多方案包独立分开管理）、任意方案更新工具、主题与候选样式自由设置以及新建配色、自由的万象设置、词库与用户词便捷同步、原小狼毫用户数据一键迁移；大量的扩展功能：输入回退、AI 助手、快捷动作、离线及在线语音输入、手写板、剪贴板历史与截图等扩展能力也一并在 Windows 上原生实现，后续扩展功能正在开发将持续更新。

**相关仓库：** [Windows 版源码（当前仓库）](https://github.com/renwei0416-maker/BambooIME-WIN) · [国内镜像（CNB）](https://cnb.cool/renwei.co/BambooIME-WIN) · [Android 版](https://github.com/renwei0416-maker/BambooIME)

**下载：** [GitHub Releases](https://github.com/renwei0416-maker/BambooIME-WIN/releases) · [CNB Releases](https://cnb.cool/renwei.co/BambooIME-WIN/-/releases) —— 最新版本 **v0.0.3**（64 位 Windows 8.1 及以上）。

---

## 界面预览

**主题工作台**：一套主题同时照亮浅色与深色，四套配色共八套浅 / 深方案。

![主题工作台](docs/images/settings-theme.png)

**候选样式**：调整候选窗的字体、字号、布局与配色，保存前用真实 Weasel 样式草稿实时预览。

![候选样式](docs/images/settings-candidate-style.png)

**原生候选窗**：平铺主题包编译后由 Weasel 原生渲染，支持横排 / 竖排、浅色 / 深色。

![原生候选窗](docs/images/candidate-window.png)

---

## 功能

### 万象拼音（内置方案包）

- 安装包预装「万象拼音·基础版」`wanxiang-base` 18.4.0：取自 BambooIME Android 版内置的万象拼音基础包，保留原方案结构与词库，许可证为 CC BY 4.0；内含全拼、双拼与九键等 10 个方案定义，部署后即可直接使用。
- 「输入配置向导」分三步完成万象拼音的配置：**输入方式 → 编码方式 → 辅助码**；确认应用之前不会写入任何文件。
- 需要辅助码时，向导会提示下载「万象 Pro 版方案包」：共 9 个变体——小鹤辅助、自然码辅助、万象辅助、首右辅助、首右+辅助、虎码首末辅助、墨奇辅助、五笔前2辅助、汉心辅助，每个约 28–30 MB。下载解压到数据目录的 `wanxiang-pro` 后写入对应配置并切换部署；取消或下载失败不会写入或切换配置。
- 「万象设置」页把 Android 万象拼音的常用开关集中到一处：**自动调频**（`enable_user_dict`）、**上下文联想**（`contextual_suggestions`）、**候选词补全**（`enable_completion`），以及可多选的**模糊音**（写成 `speller/algebra` 引用，排在编码与辅助码之前，保留原有双拼与辅助码选择）。这些开关写入对应 `<schema>.custom.yaml` 的 `patch`，只作用于当前方案；保存前备份，保存后重新部署。
- 同一页还提供方案信息、候选个数设置、打开方案文件夹、打开输入配置向导等常用入口。

### 万象模型（按需下载）

「万象设置」页里的「万象模型」是配套的 `wanxiang-lts-zh-hans.gram`（约 366 MB）LTS 语法模型。它不随安装包分发，不下载也不影响基本打字；配合方案的 `grammar` 设置，可以让长句输入更顺、更容易成句联想。

- 只随 `wanxiang-base` / `wanxiang-pro` 两个方案包使用；当前启用其它方案时只提示并禁用下载。
- 下载前同时对 CNB 与 GitHub 两个来源做一次 1 字节 Range 测速，取更快的一端先下；首选失败时自动换到另一端。
- 显示下载进度；可以取消（保留 `.part` 分片）、删除已下载的模型，或重新下载。完成后显示模型大小与保存位置。
- 下载完成后只提示点击页面上方的「重新部署」或重启输入法，**不会自动部署**。

### 独立设置中心

BambooIME 在 Windows 上有一个自己的设置中心（`BambooSettings.exe`，C# / WinForms，运行于 .NET Framework 4.8），不依赖浏览器。侧栏共 22 页，分六组：

| 分组 | 页面 |
| --- | --- |
| 工作台 | 概览、方案管理、方案工具 |
| 输入配置 | 输入配置向导、万象设置 |
| 外观配置 | 主题、候选样式、状态条指示器 |
| 数据与维护 | 数据与迁移、词库导入、用户词管理、更新与关于 |
| 扩展能力 | 扩展功能、语音输入、输入回退、AI 助手、快捷动作、手写板、剪贴板、截图 |
| 输入统计 | 输入报告、统计设置 |

- **概览**：当前输入方案及其所属目录、当前主题、输入法服务状态与常用操作一眼可见。
- **方案管理**：方案包、启用的输入方案与当前选择都在这里管理；可以下载、导入、启用、切换与删除。
- **方案工具**：从 GitHub / Gitee 获取完整方案包——内置 9 个来源（万象拼音、白霜拼音、雾凇拼音、墨奇音形、凇鹤拼音、极点五笔86、倉頡輸入、虎码、郑码），也可添加自定义仓库；先「检查变更」预览逐文件差异再写入，支持全量 / 增量、备份后覆盖、体检修复、备份恢复与历史记录。
- **万象设置**：方案信息、万象模型与万象拼音的常用开关，见上。
- **状态条指示器**：按需勾选悬浮状态条上的按钮，保存后即时生效；状态条可拖动，全部取消时自动隐藏。也可以勾选「关闭状态显示条」整体隐藏状态条，各按钮偏好保留。
- **更新与关于**：版本信息、更新源与许可来源；检查更新时同时读取 GitHub 与 CNB 的更新清单，自动选择可连接且较快的下载线路。
- **手写板**：离线鼠标手写识别，停笔后自动出候选，点击候选上屏。
- **剪贴板**：本机剪贴板历史，支持分类筛选、搜索、收藏、多选与图片缩略图预览，点击条目即可粘贴。
- **截图**：框选屏幕区域，复制到剪贴板或保存为 PNG。
- **输入统计**：仅在本机记录输入汇总指标；在「输入报告」查看与导出报告，在「统计设置」暂停或清空统计。

### 主题与候选样式

- 安装包自带「苍竹」主题包：汇集 **青瓷·雨、墨玉·夜、苍竹·晨露、宣纸·暖** 四套配色，每套各有浅色与深色，共 **8 套**方案；一套主题同时照亮浅色与深色。
- 主题工作台以主题文件为「主题包」：`themes\Bamboo.yaml` 是只读基础文件，用户的修改写入同目录的 `Bamboo.custom.yaml`（Rime patch），编译产物为 `themes\build\Bamboo.yaml`。可以新建 / 删除主题、设置浅色与深色角色、复制配色、查看或编辑补丁原；保存时可选择「仅保存主题文件并编译（不部署）」或「保存并部署」，也可以还原草稿。
- 候选样式页可调整候选窗的文字、布局与配色：主字体 / 序号字体 / 注释字体与字号、横竖排与对齐方式、行距、边距、圆角、预编辑与内嵌预编辑、颜色等；页面上方提供**真实 Weasel 样式草稿预览**（不落盘），保存时写入 companion 补丁，随时可以还原草稿。
- 主题页的配色卡每行两张，每张卡只保留「启用配色」；可按配色设置是否随系统深浅色自动切换深浅配对。
- 设置中心顶栏可在「浅色 / 深色」之间切换外观；深色外观使用品牌竹绿强调色。

### 状态条

- 输入法会话激活时，屏幕上的悬浮状态条提供六类按钮：中 / 英切换、caps 大小写指示（仅指示）、半角 / 全角切换、中文标点切换、语音输入（麦克风）与设置入口（齿轮，固定在最右端）。
- 麦克风左侧有一个尖端朝上的三角按钮，点开三角菜单可进入**符号面板**、**手写板**、**剪贴板**与**截图**；每个菜单项都配有对应的图标。
- 在「状态条指示器」页勾选要显示的按钮；拖动状态条可调整位置。勾选「关闭状态显示条」可整体隐藏状态条（各按钮偏好保留）。
- 同一页的「配色方式」可选默认样式或「跟随主题配色」：状态条、展开的三角菜单与符号面板跟随当前实际生效的候选主题（含明暗）。

### 输入回退

拼写时键入触发码，把刚上屏的文字删掉重来。默认触发码是 `qq/`，可以在「输入回退」页设置多组触发码。

- 触发判定在拼写末尾做**后缀匹配**：已输入拼写以触发码前缀结尾、本次键入补上末字符即可触发；中文 / 全角标点也能键入，服务端会统一归一化为英文半角。
- 回退账本记录最近 **50** 笔上屏（Rime 提交与 BambooVoice 实际键入的文字都记入），单次最多回退 **500** 个码点（可在 1–2000 之间调整）；一笔含多句时从最近的一笔往回删。
- 删除由服务端后台线程用 `SendInput` 注入退格键完成：触发后等 120 ms 让界面清掉未上屏的编码，再按每批最多 8 个、批间隔 5 ms 发送；若这期间前台窗口变了就放弃，不动账本。
- 没有可回退的内容、光标处内容已变化、实际发送失败等情况都会用置顶提示浮窗说明原因，不会静默失败。

### AI 助手

不挂载 Lua 脚本，直接由 Windows 原生实现。拼写时键入模式码进入 / 切换 AI 模式，再用组合键或双击发送键把文字交给 AI；回复写入光标处，并记入回退账本。

- **9 个内置模式**：`ai;` 默认、`eg;` 英文翻译、`jp;` 日文翻译、`rs;` 润色、`fy;` 中文翻译、`jd;` 校对、`kx;` 扩写、`hf;` 回复、`lt;` 聊天。
- **触发方式**：默认 `Ctrl+;` 把当前文字交给 AI（需要至少一个修饰键加一个可打印 ASCII 键，默认组合也可改）；默认 `Ctrl+Alt+;` 由服务端后台线程直接读剪贴板全文发送；还可以勾选「双击发送键」（默认发送键 `/`，拼写为空时连按两次即发送，默认关闭）；`tc;` 退出 AI 模式并丢弃当前拼写；`jt;` 把剪贴板文本发给 AI；勾选「没有选择模式时用『默认』模式」后，未先进入 AI 模式也可以直接按组合键或双击发送键。
- **发什么**：默认取「最近上屏的一句」——从最近一条上屏文字往回拼到上一个断句标点之后（一句话分几次上屏也能拼齐），只发最后一句（含结尾标点）；也可以选只用已上屏的文字、只用拼写内容等来源，并设置结束标点。
- **接口**：OpenAI 兼容 Chat Completions，默认 `https://api.deepseek.com/v1/chat/completions`、模型 `deepseek-flash`；接口地址、模型、API Key、生成参数、触发键、内容来源与结束标点都在「AI 助手」页设置。
- **模式可编辑**：每个模式的名称、触发码与系统提示词都能修改，也能新增或删除模式；模式码不区分大小写，键入其它模式码可以直接切换。
- **隐私**：AI 的 API Key 用 Windows DPAPI（当前用户）加密保存在 `<数据根>\bamboo-ext.conf`，落盘只存密文；请求失败、忙、无内容等用置顶浮窗提示。
- 诊断日志 `%TEMP%\BambooIME\bamboo-diag.log` 只记长度与码点数，不记输入内容。

### 快捷动作

在拼写中键入触发码，直接发送常用按键：撤销、复制、删行、移动光标、搜索与切换 AI 模式。

- 内置 **26** 项预置触发码，例如 `z;` = `Ctrl+Z`、`y;` = `Ctrl+Y`、`a;` = `Ctrl+A`、`c;` = `Ctrl+C`、`v;` = `Ctrl+V`、`xx;` = `Ctrl+X`、`s;` = ↑、`x;` = ↓、`g;` = End、`t;` = Home、`d;` = Delete、`aa;` = `Ctrl+A` 后 `Ctrl+C`、`ff;` = 转为符号、`f;` = 用最近上屏的文字搜索（默认百度）。完整默认表见「快捷动作」页。
- 「快捷动作」默认关闭，需要在「扩展功能 → 快捷动作」页开启；触发码可以自行增删改。
- 普通按键动作由服务端后台线程用 `SendInput` 合成并发送；多步动作用 `-` 或 `,` 分隔（如 `ctrl+a-ctrl+c`），最多 12 步，步间间隔默认 30 ms，可调 0–500 ms。
- 还支持特殊动作：`@to-symbol` / `@to-symbol-include` 复用回退账本把最近的符号转成标点、`@delete` 删除最近一笔、`@ai` / `@ai:<名字>` 切换 AI 模式、`@search` 用最近上屏的文本打开搜索。
- 与「输入回退」共用同一份账本与后缀匹配规则；触发码冲突时以「输入回退」为准。

### 语音输入

- **离线引擎**：Sherpa-ONNX 480 ms 流式 Zipformer 中英标点模型（`sherpa-onnx-x-asr-480ms-streaming-zipformer-transducer-zh-en-punct-2026-06-05`），完全在本机运行，无需联网与 API Key，支持中英混合识别与自动标点。
- 模型在「扩展功能 → 语音输入」页按需下载：下载约 557 MB，解压后约 588 MB；下载优先走 CNB 镜像，失败后自动回退 GitHub；完成后校验文件大小与 SHA-256，再用内置 7z 解压并只保留模型文件。
- **在线引擎（可选）**：「豆包在线 · 官方 API」（填写自己的 API Key）或「豆包在线 · 免 Key 实验通道」（无需 API Key，可能限流，失败时请改用官方 API 或离线引擎）。在线引擎会把音频发送到豆包服务器，页面会明确提示；官方 API 的 Key 同样用 DPAPI 加密保存在本机。
- **怎么用**：默认全局热键 `Ctrl+Alt+V`（可在页面修改），也可以点状态条上的麦克风；识别结果可以「整段上屏」或「直接上屏」。
- 语音上屏的文字同样记入回退账本，可以用输入回退删掉。

### 符号面板

从状态条三角菜单打开「符号面板」，把常用符号集中到一处，点一下即可上屏。

- 共 **24 个页签、55 个分组、5,308 条符号**；记录常用收藏与使用次数，常用符号排在前面。
- 点击符号直接上屏到当前输入框，面板保持打开，可以连续点击；清除常用记录前会先确认。
- 符号面板使用固定深色界面，右上角有关闭按钮；也可随状态条切换为跟随主题配色。

### 手写板

- 从状态条三角菜单打开「手写板」：用鼠标（或触控板）写下一整字，停笔后自动识别并给出 4 个候选。
- 点击候选字即上屏到当前输入框；手写板不抢输入焦点，失焦时不会注入文字。
- 识别模型随安装包分发，完全离线运行；在「手写板」页可以调整自动识别延时（默认 700 毫秒）、候选数量、是否显示拼音与画笔粗细。

### 剪贴板

- 从状态条三角菜单打开「剪贴板」：自动记录复制过的文本、链接、电话、邮箱、地址与图片，支持按类型筛选、关键词搜索（`Ctrl+F`）、收藏、删除与撤销、多选与清空。
- 点击条目即可粘贴到当前输入框；文本直接上屏，不覆盖剪贴板原有内容；图片以位图粘贴。
- 默认隐藏敏感内容（可按需自定义敏感关键词）；连续复制多张图片时每批最多保存 10 张、单张不超过 20 MB。
- 在「剪贴板」页可以开关监听、设置历史上限（默认 100 条，可调 20–500 条）、配置敏感词与单行粘贴；历史只保存在本机。

### 截图

- 从托盘菜单或状态条三角菜单点「截图」，也可以运行 `WeaselServer.exe /screenshot`。
- 拖拽框选屏幕区域；拖动选区或八个手柄可调整范围。按 `Enter` 或双击选区执行默认动作，按 `C` 复制到剪贴板，按 `S` 保存为 PNG，按 `Esc` 或右键取消；方向键可微调选区（按住 `Shift` 步长更大）。
- 截图以 PNG 与位图两种格式放入剪贴板，并记入剪贴板历史；保存时写入默认目录 `%USERPROFILE%\Pictures\BambooIME`，文件名形如 `截图-20261225-141302.png`，同名时自动追加 `-2`、`-3`。
- 在「截图」页可设置默认动作（复制到剪贴板 / 保存为图片）与保存位置。

### 输入统计

- 「输入报告」按近 7 天、近 30 天或全部区间统计输入字数、按键次数、平均速度、最高速度、平均码长与活跃天数，并用趋势柱、分布环、Windows 键盘热力与方案使用前三展示。
- 统计只在本机计算并保存在数据根 `stats\input-stats.tsv`，只记录按日汇总的计数，不记录输入原文、候选词、剪贴板内容或语音音频，也不会上传。
- 报告可导出为 PNG 或复制文字摘要；在「统计设置」页可以暂停统计或清空数据，清空后立即生效。

### 词库与用户词

- **词库导入**：把 Rime 词库加入当前方案的主词库，只追加 `import_tables`，可逐个移除；写入前备份，失败可回滚。
- **用户词管理**：备份、恢复、导入导出用户词典，并可通过 WebDAV 在自己的多台设备之间同步。
- **数据与迁移**：管理独立数据根、备份与旧版 Rime 迁移。

### 独立数据根，与官方小狼毫并存

- 安装目录 `%ProgramFiles%\BambooIME`，数据根 `%APPDATA%\BambooIME`，使用独立的卸载键与开机自启项、独立的 TSF GUID、独立的 IPC 管道。
- 与官方小狼毫可以同时安装、同时出现在输入法列表里，互不影响；需要旧版 Rime 的配置或词库时，在「数据与迁移」页做迁移。
- 设置中心左侧栏底部显示当前版本号，顶栏可切换「浅色 / 深色」外观。

---

## 安装

### 系统要求

- 64 位 Windows 8.1 / 10 / 11。
- 设置中心运行于 Microsoft .NET Framework 4.8；系统尚未安装时，请先从微软官网安装。

### 下载

| 来源 | 地址 |
| --- | --- |
| GitHub Releases（主） | [renwei0416-maker/BambooIME-WIN/releases](https://github.com/renwei0416-maker/BambooIME-WIN/releases) |
| CNB Releases（国内） | [renwei.co/BambooIME-WIN/releases](https://cnb.cool/renwei.co/BambooIME-WIN/-/releases) |

最新版本 **v0.0.3**，安装文件 `BambooIME-0.0.3-setup.exe`：

- 大小：**39,119,844 字节**（约 37.3 MB）
- SHA-256：`7ce0b1ad828f990e9d74820c1be06541cc19df201b111ddda671da4224201552`

> **注意：** v0.0.3 安装包尚未做代码签名。首次运行若出现「Windows 已保护你的电脑」的 SmartScreen 提示，请先核对上面的文件名、大小与 SHA-256，再点击「更多信息 → 仍要运行」。

### 安装步骤

1. 双击 `BambooIME-0.0.3-setup.exe`（需要管理员权限），按提示完成安装。安装目录为 `%ProgramFiles%\BambooIME`，用户数据在 `%APPDATA%\BambooIME`。
2. 安装结束页面可以勾选启动设置中心。首次启动会打开**输入配置向导**：依次选择输入方式、编码方式与辅助码。只想用万象拼音基础版的全拼 / 双拼，第三步选「不使用」辅助码即可；需要辅助码时向导会引导下载对应的万象 Pro 变体（约 28–30 MB）。
3. 按向导提示确认应用并部署。之后在 Windows 任务栏的语言栏或 `Win + 空格` 中选择「**BambooIME 苍竹输入法**」。
4. 日常调整：从开始菜单打开「BambooIME 设置中心」，或在输入时点击状态条上的齿轮。改完设置保存后，按页面提示「重新部署」或重启输入法生效。
5. 想删除已下载的万象模型、语音模型，或要取消下载，都可以在对应设置页里操作。

---

## 从源码构建

Windows 版源码以 [rime/weasel 0.18.0](https://github.com/rime/weasel)（上游提交 `4a21139c6cbd7157da36e404369e9ab596b931e6`）为基：仓库内保留了上游的 `weasel.sln` / `build.bat` 构建入口，并合入了 BambooIME 的模块。

- 构建环境：Visual Studio 2022 Build Tools（MSVC v143，实测 14.44.35207）、Boost 1.84.0、NSIS（安装包）等；上游依赖与步骤见 [INSTALL.md](INSTALL.md)。
- 子模块：`librime`、`plum`（见 `.gitmodules`），请用 `git submodule update --init --recursive` 拉取。
- 依赖与产物准备：构建所需的 Boost、第三方依赖与部分工作区级脚本（工作区根目录的 `deps/`、`scripts/`、`tests/`、`docs/`）不在本仓库内；本仓库收录的是 `src/weasel` 产品源码树，以及本 README 使用的 `docs/images/` 截图。
- 设置中心与语音宿主使用 C# 编译器 `csc` 以 `/optimize+` 编译；预览程序 `BambooPreview` 是 C++ 原生宿主；语音运行时 DLL 位于 `bamboo/voice/runtime/`，安装时随包分发。

## 仓库结构

| 路径 | 说明 |
| --- | --- |
| `bamboo/` | BambooIME 自有数据：`seed/` 预装万象拼音基础包，`themes/` 默认主题包，`voice/runtime/` 语音运行时 DLL，`THIRD-PARTY-NOTICES.txt` 第三方组件声明 |
| `BambooSettings/` | C# WinForms 设置中心（22 页） |
| `BambooVoice/` | 语音输入宿主：录音、Sherpa 离线识别、豆包在线引擎、文字注入与浮窗 |
| `BambooPreview/` | 候选窗原生预览宿主（供设置中心实时预览使用） |
| `WeaselTSF/` `WeaselServer/` `WeaselIPC/` `WeaselIPCServer/` `WeaselUI/` `WeaselDeployer/` `WeaselSetup/` | Weasel 0.18.0 内核与 BambooIME 的改动：独立 TSF / 服务端、扩展功能服务端实现、注入、状态条等 |
| `librime/`、`plum/` | 上游子模块：Rime 引擎与配置工具 |
| `resource/` `include/` `lib/` `lib64/` `output/` | 资源、头文件、依赖与构建输出 |
| `docs/images/` | 本 README 使用的界面截图 |

---

## 版本

| 版本 | 日期 | 说明 |
| --- | --- | --- |
| v0.0.3 | 2026-12-25 | 全新 Fluent 设置中心与深色竹绿配色、输入统计、状态条总开关、双源更新检查 |
| v0.0.2 | 2026-12-25 | 新增符号面板、手写板、剪贴板历史与截图 |
| v0.0.1 | 2026-12-24 | 首个公开版本 |

### 0.0.3 主要更新

- **设置中心界面重构**：采用 Win11 Fluent 风格外壳（无边框标题栏、带分组图标的分组侧栏、页内二级页签），概览页重新设计；侧栏重组为六组 22 页，并新增「输入统计」分组。
- **深色外观与主题卡片**：深色外观改用品牌竹绿强调色；主题页每行显示两张配色卡，每张卡只保留「启用配色」与「根据系统配色自动切换深浅」选项。
- **输入统计**：新增「输入报告」与「统计设置」页，统计输入字数、按键次数、速度、码长与活跃天数，提供趋势、分布、键盘热力与方案使用图表，支持导出 PNG、复制摘要、暂停与清空；只保存在本机，不记录原文，也不上传。
- **状态条**：可在「状态条指示器」页整体关闭状态条（按钮偏好保留）；三角菜单收窄并配上图标。
- **更新检查**：同时读取 GitHub 与 CNB 两个更新源，自动选择可连接且较快的下载线路。
- **其他**：概览页显示当前输入方案的所属目录（仅文件夹名）。

### 0.0.2 主要更新

- 新增**符号面板**：24 个页签、55 个分组、5,308 条符号，常用收藏与使用次数；状态条新增三角菜单入口。
- 新增**离线手写板**：鼠标书写，停笔自动识别，点击候选上屏。
- 新增**剪贴板历史**：文本、链接、电话、邮箱、地址与图片六类自动归类，支持搜索、收藏、多选与图片缩略图。
- 新增**截图工具**：框选屏幕区域，复制到剪贴板或保存为 PNG；托盘菜单、三角菜单与命令行均可唤起。
- 状态条支持「跟随主题配色」；设置中心新增手写板、剪贴板、截图页，共 20 页，侧栏排版更新。
- 修复输入法服务未就绪或重启后需要重新激活才能恢复、状态条要等首次按键才刷新的问题。

### 0.0.1 主要更新

- 以 Weasel 0.18.0 为内核的 Windows 版首次发布：独立安装目录、卸载 / 自启项、TSF、IPC 与数据根，可与官方小狼毫并存。
- 预装万象拼音基础版 18.4.0；输入配置向导；万象 Pro 变体下载与 9 个变体；万象设置（自动调频、上下文联想、候选词补全、模糊音）；万象 LTS 模型按需下载与双源测速。
- 苍竹主题包（青瓷·雨、墨玉·夜、苍竹·晨露、宣纸·暖，4 套配色 × 浅 / 深 = 8 套）；主题工作台；候选样式真实原生预览；平铺主题包。
- 独立设置中心 17 页：概览、方案管理、方案工具（内置 9 个来源 + 自定义 GitHub / Gitee 仓库、差异预览、备份恢复、体检修复）、主题、候选样式、万象设置、状态条指示器、数据与迁移、词库导入、用户词管理（含 WebDAV 同步）、更新与关于等。
- 四个扩展能力：输入回退（`qq/`）、AI 助手（9 个模式、OpenAI 兼容接口）、快捷动作（26 项预置触发码）、离线语音输入（Sherpa 480 ms 流式模型）与可选的豆包在线引擎。
- 安装包 `BambooIME-0.0.1-setup.exe`（34,996,501 字节，SHA-256 `b81b2e76…`）在 GitHub 与 CNB 双端发布。

### 已知边界

- v0.0.3 安装包尚未做代码签名，首次运行可能出现 SmartScreen 提示。
- 万象 LTS 语法模型与离线语音模型不随安装包分发，需在对应设置页按需下载。
- 更新检查同时使用 GitHub 与 CNB 两个发布源（两者的 Release 中均提供 `update-win.json`），会自动选择可连接且较快的线路。

---

## 隐私

- BambooIME 不收集输入内容，没有内置遥测或统计上报；输入记录、词库、主题与扩展配置都保存在本机数据根 `%APPDATA%\BambooIME`。
- **输入统计**默认开启，只在本机按日汇总计数（输入字数、按键次数、速度、码长、方案使用等），不记录输入原文、候选词、剪贴板内容或语音音频，也不会上传；可在「统计设置」页暂停或清空，或在「输入报告」页导出 PNG / 复制摘要。
- 以下功能会按需联网，且都需要你主动使用：
  - 方案工具从 GitHub / Gitee 获取方案包；万象拼音方案、万象 Pro 变体、万象 LTS 模型从 GitHub / CNB 下载；离线语音模型同样从 CNB / GitHub 下载。
  - **AI 助手**会把要处理的文字发送到你设置的 AI 接口；接口、模型与 API Key 都由你配置。
  - **豆包在线语音**会把音频发送到豆包服务器；选择离线引擎时语音完全在本机识别，不联网。
  - **WebDAV 同步**只连接你自己填写的服务器。
- AI 助手与豆包官方 API 的 API Key 使用 Windows DPAPI（当前用户）加密保存在本机，落盘只存密文。
- 诊断日志 `%TEMP%\BambooIME\bamboo-diag.log` 只记录长度、码点数等诊断信息，不记录输入内容。
- **剪贴板历史**与**截图**只保存在本机：剪贴板历史与图片缩略图保存在数据根 `%APPDATA%\BambooIME`；截图保存在「截图」页设置的文件夹（默认 `%USERPROFILE%\Pictures\BambooIME`），不会上传。

---

## 上游与许可

本项目基于 [rime/weasel](https://github.com/rime/weasel) 0.18.0（小狼毫）继续开发：Windows 内核、安装框架与 Rime 配置体系来自上游，BambooIME 在其上增加了独立身份、预装万象方案、主题系统、设置中心与扩展功能。上游的安装说明（[INSTALL.md](INSTALL.md)）、变更日志（[CHANGELOG.md](CHANGELOG.md)）与致谢均予保留。

BambooIME Windows 源码沿用上游 GPLv3 许可发布，完整条款见 [LICENSE.txt](LICENSE.txt)；第三方组件的许可与来源汇总见 [bamboo/THIRD-PARTY-NOTICES.txt](bamboo/THIRD-PARTY-NOTICES.txt)。

### 代码与依赖

- **Rime / Weasel 0.18.0** — GPLv3；上游提交 `4a21139c6cbd7157da36e404369e9ab596b931e6`；[github.com/rime/weasel](https://github.com/rime/weasel)。
- **librime 1.19.0** 及 Rime 依赖（Boost、Lua、leveldb、marisa、yaml-cpp、OpenCC 等）；[github.com/rime/librime](https://github.com/rime/librime)。
- **Boost 1.84.0**（构建期使用，部分库静态链接）— Boost Software License 1.0。
- **7-Zip**（`7z.exe`、`7z.dll`）— GNU LGPLv2.1+（另有 unRAR 限制）；**curl** — curl license；**.NET Framework 4.8** — Microsoft。
- **WinSparkle**、**glog**、**Google Test**、**LevelDB**、**marisa-trie**、**plum**、**yaml-cpp** 等上游依赖，许可见上游仓库与 `LICENSE.txt`、`bamboo/THIRD-PARTY-NOTICES.txt`。

### 模型与数据

- **万象拼音 wanxiang-base 18.4.0** — 作者 amzxyz，许可 CC BY 4.0，来自 [amzxyz/rime-wanxiang](https://github.com/amzxyz/rime-wanxiang)。预装包内保留原 `README.md` 与许可声明；`bamboo-package.json` 记录来源、版本与许可证。万象 Pro 变体按需从同一上游的 Releases 下载。
- **万象 LTS 语法模型** `wanxiang-lts-zh-hans.gram` — 来自 [amzxyz/RIME-LMDG](https://github.com/amzxyz/RIME-LMDG) 的 LTS 发布；按需下载，不随安装包分发。
- **离线语音模型** — 来自 [k2-fsa/sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx) 的 ASR 模型 `sherpa-onnx-x-asr-480ms-streaming-zipformer-transducer-zh-en-punct-2026-06-05`；按需下载。
- **苍竹图标与品牌资源** — 取自同一作者的 [BambooIME Android 版](https://github.com/renwei0416-maker/BambooIME)。

### 上游致谢

以下致谢沿用自 Weasel 0.18.0 的上游 README：

- **输入方案设计**：【朙月拼音】系列及【八股文】词典（维护者：佛振、瑾昀；部分数据来源于 CC-CEDICT、Android 拼音、新酷音、opencc 等开源项目）；【注音／地球拼音】（维护者：佛振、瑾昀）；【仓颉五代】（发明人：朱邦复先生；码表源自 www.chinesecj.com；构词码表作者：惜缘）。上游 README 还提到五笔、粤拼、上海／苏州吴语、中古汉语拼音、国际音标等众多方案，它们可由 [rime/plum](https://github.com/rime/plum) 下载安装。
- **程序设计**：[佛振](https://github.com/lotem)、[邹旭](https://github.com/zouxu09)、[Xiangyan Sun](https://github.com/wishstudio)、[Prcuvu](https://github.com/Prcuvu)、[nameoverflow](https://github.com/nameoverflow)、[fxliang](https://github.com/fxliang)、[Azuk 443](https://github.com/determ1ne) 等，完整名单见 [代码贡献者](https://github.com/rime/weasel/graphs/contributors)。
- **美术**：图标设计 / [Patricivs](https://github.com/Patricivs)；配色方案 / Aben、P1461、Patricivs、skoj、佛振、五磅兔。
- **上游引用的开源软件**：Boost C++ Libraries（Boost Software License）、curl（MIT/X 衍生许可）、google-glog（BSD 3-Clause）、Google Test（BSD 3-Clause）、LevelDB（BSD 3-Clause）、librime（BSD 3-Clause）、marisa-trie（BSD 2-Clause, LGPL 2.1）、OpenCC（Apache 2.0）、plum（LGPLv3）、WinSparkle（MIT）、yaml-cpp（MIT）、7-Zip（GNU LGPLv2.1+ with unRAR restriction）。

### 本项目新增

BambooIME 在 Weasel 0.18.0 之上新增的部分包括：独立安装目录 / TSF GUID / IPC 管道 / 数据根的与官方小狼毫并存改造；`BambooSettings/` 设置中心、`BambooVoice/` 语音宿主、`BambooPreview/` 原生预览；`bamboo/` 预装方案与主题数据；服务端与 TSF 的输入回退、AI 助手、快捷动作、语音上屏、状态条等扩展实现；以及安装器与品牌资源。这些新增代码随本仓库以 GPLv3 发布。

---

## 相关链接

- **Android 版仓库**：<https://github.com/renwei0416-maker/BambooIME>
- **Windows 版仓库（GitHub）**：<https://github.com/renwei0416-maker/BambooIME-WIN>
- **Windows 版镜像（CNB）**：<https://cnb.cool/renwei.co/BambooIME-WIN>
- **Windows Releases（GitHub）**：<https://github.com/renwei0416-maker/BambooIME-WIN/releases>
- **Windows Releases（CNB）**：<https://cnb.cool/renwei.co/BambooIME-WIN/-/releases>
- **上游 Weasel**：<https://github.com/rime/weasel>
- **Rime 中州韵引擎**：<https://github.com/rime/librime>
- **万象拼音**：<https://github.com/amzxyz/rime-wanxiang>
- **万象 LTS 模型**：<https://github.com/amzxyz/RIME-LMDG>

问题反馈与功能建议欢迎在 [本仓库的 Issues](https://github.com/renwei0416-maker/BambooIME-WIN/issues) 提出；与 Weasel 内核相关的通用问题也可以反馈给 [rime/weasel](https://github.com/rime/weasel/issues) 或 [rime/home](https://github.com/rime/home/issues)。

谢谢！
