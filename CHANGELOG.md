# Changelog

## [1.0.1](https://github.com/Qlty1225/TaskChoir/releases/tag/v1.0.1)

- 让成员直接绘制图片。在协作台和桌面助手中预览，支持 PNG 导出及基础 SVG 另存。只收到文字时会提示缺图。盲选支持匿名看图，ACP 报错会指出失败阶段。
- Preview agent drawings in the workspace and desktop assistant. Save PNG or supported SVG and identify missing images. ACP errors identify the failed stage without exposing raw responses.

## [1.0.0](https://github.com/Qlty1225/TaskChoir/releases/tag/v1.0.0)

### 首个公开版 · Windows x64

- **主控协作**。输入目标，从 2 至 6 人中指定主控。先核对计划，或在确认的范围内授权自动分工、转交、复核和返工。也可以手动安排并行、交叉复核和接力。
- **中途调整**。从桌面助手查看团队进度。接管自动分工后，向选中的待发步骤补充文字或听写要求，核对后再转交。可单独请求取消正在进行的调用并暂停队列。
- **语音和屏幕**。本机听写、可选朗读和有次数与时间上限的语音对话。框选画面、遮挡隐私，再决定是否向支持图片的成员分享单帧。支持在本机标记位置和经确认的单步导航。
- **成员和记录**。配置 CLI、ACP 或 API 成员，按任务调整模型与可用的推理强度。工作目录和记录目录独立设置。查看调用回执、恢复已保存的进度、导出答复。
- **项目验收**。在副本上检查选中文件的修改，比较候选、核对差异，单独确认写回。内置分页示例和文件协作演练可离线运行。

公开版本从 v1.0.0 开始。此前的本机构建使用独立的开发编号。程序未签名，安装前可核对随包发布的 SHA-256 校验文件。详见[中文指南](README.zh-CN.md)。

### First public release · Windows x64

- Let a coordinator plan, delegate, review and request revisions within a confirmed scope. Manual parallel, peer review and relay workflows are available.
- Follow progress in the floating assistant, take over future steps and type or dictate changes for selected unsent assignments. Review each amended handoff before sending.
- Dictate locally, opt into limited voice chat, mask a selected screen area and share a reviewed still with a compatible agent. Confirm supported navigation actions one at a time.
- Configure CLI, ACP and API agents. Choose models and supported reasoning levels per task, set separate working and history folders and inspect individual call receipts.
- Review proposed changes in project copies before writing files. Try the built-in pagination and file exercises offline.

Local development builds used separate version numbers. This Windows executable is unsigned. Check the published SHA-256 checksum before use. See the [English guide](README.en.md) and [security notes](SECURITY.md).
