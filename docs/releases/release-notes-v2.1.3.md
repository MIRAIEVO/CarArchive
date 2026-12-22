# CarArchive 2.1.3

- 更新 235 个品牌、5,421 个车型目录的命名指南。BMW 保留确认的 xDrive、M xDrive 等驱动标识，沿用车系前缀、底盘号和 LCI。分别处理 Audi 衍生车系、Mercedes-Benz、AMG、Maybach 和 Alpina。
- 自动命名要求完整车型一致。编辑最终目录名时，回车只提交输入，点击候选项才使用建议。
- AI 识别和网页查证要求所有可见特征相符且有唯一证据，否则退回基础车型。优先核对可辨读的尾标。
- 复制图片和 AI 上传均从原始像素裁切并以高质量 JPEG 编码。大图会增加流量和内存占用，服务端仍可能限制大小或重新采样。
- 当前组之后五组的照片在后台按先主图、后其余照片的顺序预读。内存预算 256 MiB，分组删除、窗口变化或退出时释放不再需要的原图缓存。

完整解压 Windows x64 便携包后运行根目录 CarArchive.exe。建议保留旧版 Data 备份。

共同作者为 MIRAIEVO、Codex（OpenAI）和 GitHub Copilot（Microsoft）。
