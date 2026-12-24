BambooIME 苍竹输入法 for Windows
==============================

BambooIME 是基于 Rime / Weasel 的 Windows 输入法前端。安装后默认启用内置的万象拼音基础方案（wanxiang-base），并首次初始化一个可直接使用的用户目录。

一、用户目录
------------
默认位置：%APPDATA%\BambooIME
实际位置可在「BambooIME 设置中心 → 通用」中查看，也可由环境变量 BAMBOOIME_ROOT 指定。

  BambooIME\
    bamboo.json              设置中心状态：当前方案、主题、外观等
    profiles\
      wanxiang-base\         一个完整输入方案（方案文件、词典、lua、opencc 及其 build）
      <其他方案>\            由「输入方案 → 导入方案」加入
    themes\
      bamboo-jade\           薄荷青（浅色 / 深色）
      bamboo-ink\            墨玉（浅色 / 深色）
      bamboo-paper\          宣纸（浅色 / 深色）
      bamboo-celadon\        青瓷（浅色 / 深色）
    updates\                 可选下载的更新包

每个 profile 目录内可包含 <方案>.schema.yaml、dict.yaml、default.yaml、lua、opencc 等文件。Rime 的 build 目录与当前方案位于同一 profile 目录中。

二、切换方案
------------
打开「BambooIME 设置中心 → 输入方案」：点击卡片即可切换当前方案。切换会通过 WeaselServer / WeaselDeployer 完成重启与重新部署，并更新注册表 BambooActiveProfile。请等待部署结束后再开始输入。
内置 wanxiang-base 与自行导入的方案使用同一套目录结构。导入方案时请选择方案的顶层目录（其中应包含 *.schema.yaml）；设置中心会把它复制到 profiles，而不是直接引用原位置。

三、主题与外观
--------------
「主题」页提供预设与自定义主题，「外观」页调整浅色 / 深色 / 跟随系统、候选框透明度与字体大小。每个主题含 UI 配色与 Rime 候选框配色；应用时只写入 weasel.custom.yaml 的受管键，并在 .bamboo\backups 留有备份。

四、万象拼音设置与方案向导
----------------------------
「万象拼音」页显示当前方案是否为 wanxiang-base、版本与功能开关（可写 default.custom.yaml / wanxiang.custom.yaml）。「输入方案向导」用于导入并启用一个方案；所有改动只会写入 profile 内的配置。

五、更新
--------
「更新」页检查 BambooIME 自有发布源：
https://github.com/renwei0416-maker/BambooIME/releases/latest/download/update-win.json
设置中的 update_feed 可改为其他 HTTPS 地址。更新包不会被静默安装；页面显示版本、说明与下载地址，由用户决定是否下载和安装。本项目不连接上游 Weasel 的 Sparkle 更新源。

六、品牌与兼容性
----------------
程序、设置中心、托盘菜单、安装器与快捷方式使用 BambooIME 名称与苍竹图标。BambooIME 使用独立的安装目录（默认 Program Files\BambooIME）、注册表键（Software\BambooIME 与 Software\WOW6432Node\BambooIME）、TSF TIP 标识、进程互斥与 IPC 名称，可与官方小狼毫并存。为保持 Rime 生态兼容，rime.dll、WeaselServer.exe、WeaselDeployer.exe、WeaselSetup.exe 与配置文件 weasel.custom.yaml 保留上游文件名；这些程序只读写 BambooIME 自己的注册表与数据目录。

七、卸载
--------
从「设置 → 应用 → 已安装的应用」或开始菜单卸载 BambooIME。卸载会移除程序与 TSF 注册；默认不会删除 %APPDATA%\BambooIME 中用户自建的方案、主题和词库，如需彻底清理请手动删除该目录。

八、许可与致谢
--------------
BambooIME 基于 Rime / Weasel（GNU GPL v3）。完整许可见安装目录 LICENSE.txt，第三方组件见 THIRD-PARTY-NOTICES.txt。感谢 Rime 社区、万象拼音与所有上游贡献者。
