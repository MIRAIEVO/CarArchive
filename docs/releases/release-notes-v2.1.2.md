# CarArchive 2.1.2

- 修复导入数据或移动硬盘离线后，空目录命名指南导致识别结果无法填写的问题。品牌和车型建议使用本地快照，后台刷新，重复查询直接复用结果。
- 合并高频滚轮输入，限制同时解码的预览数量。放大预览最长边为 4096 像素，原文件与 AI 上传精度保持不变。
- 识别和复制验证提示词仅将确认加装的原厂及第三方选配套件写入 Package，排除该版本标配。
- 重新学习车型目录，完善 Audi Sport、BMW M、Alpina、Maybach 等命名规则。补充品牌图标和备用图标。

完整解压 Windows x64 便携包后运行根目录 CarArchive.exe。建议保留旧版 Data 备份。

共同作者为 MIRAIEVO、Codex（OpenAI）和 GitHub Copilot（Microsoft）。
