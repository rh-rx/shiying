<p align="center">
  <img src="docs/images/cover.png" width="100%" alt="拾映 1.9.9 · 批量保存抖音作品，导出失败清单，勾选重试">
</p>

<p align="center">
  <a href="https://github.com/rh-rx/shiying/releases/download/v1.9.9/Shiying-1.9.9.exe"><strong>下载 Windows 版 1.9.9</strong></a>　·　
  <a href="docs/guide.md#retry">失败清单与重试</a>　·　
  <a href="docs/guide.md#types">核验作品类型</a>　·　
  <a href="docs/guide.md#article">保存文章</a>　·　
  <a href="#start">快速开始</a>　·　
  <a href="#batch">批量保存演示</a>　·　
  <a href="docs/screenshots.md">界面截图</a>　·　
  <a href="docs/guide.md">图文教程</a>　·　
  <a href="docs/guide.md#troubleshooting">常见问题</a>　·　
  <a href="CHANGELOG.md">更新记录</a>
</p>

# 拾映 Shiying

拾映是一款 Windows 桌面工具。粘贴一段抖音分享文案，就能保存视频、图文、实况照片和公开长文章。想从同一位博主的主页挑几条作品，可以先按序号、类型和标题筛选，再勾选下载。

**1.9.9 新增[失败清单与重试](docs/guide.md#retry)。** 批量保存后，查看每条失败原因，直接重试全部失败项，或只勾选其中几条。已完整保存的作品会跳过。部分保存的作品默认不勾选，手动勾选后会整条另存，保留原文件。

[![拾映 1.9.9 失败清单，3 条失败已勾选，1 条部分保存未勾选](docs/images/24-retry.png)](docs/guide.md#retry)

**想稍后再试？** 点「复制链接」或「导出清单」。导出的 TXT 包含所选作品的网址、标题和原因，之后可在主窗口点「导入清单」。拾映只在内存中保留最近一批的清单，开始下一批或退出前请先导出。

**[作品分类与核验](docs/guide.md#types)**　可按视频、图文、实况、文章、文字、其他筛选。每类都显示数量。点「核验类型」可检查待核验的条目。读到末页后，如果列表与主页标注的总数不同，拾映会提示差额。

1.9.9 还修复了大主页累计展示超过 1,024 条作品后可能中断的问题。作品中只有文字、没有图片和视频且带独立文字标记，才会分到「文字」。文字卡片带图片时仍按图文处理。

[![拾映 1.9.8 的作品选择窗口，按类型查看数量并核验待确认的作品](docs/images/22-types.png)](docs/guide.md#types)

**静态图片默认保存为 JPEG 或 PNG。** 图片和实况视频分别比较画质。同尺寸优先直接保留平台提供的 JPEG 或 PNG。在拾映登录过抖音的用户还可以勾选[用已保存的登录复查画质](docs/guide.md#review)。打开[画质详情](docs/guide.md#quality)能看到复查结果和实际保存尺寸。

<a id="start"></a>
## 快速开始

- **直接运行**　下载 [Shiying-1.9.9.exe](https://github.com/rh-rx/shiying/releases/download/v1.9.9/Shiying-1.9.9.exe)，双击即可启动。升级前请先关闭旧版。
- **配套文件**　[离线教程](https://github.com/rh-rx/shiying/releases/download/v1.9.9/Shiying-1.9.9-Guide.html)　·　[截图包](https://github.com/rh-rx/shiying/releases/download/v1.9.9/Shiying-1.9.9-Screenshots.zip)　·　[版本说明](https://github.com/rh-rx/shiying/releases/tag/v1.9.9)　·　[SHA-256 校验清单](https://github.com/rh-rx/shiying/releases/download/v1.9.9/SHA256SUMS.txt)
- **从源码运行**　完整解压源码包，双击 `build.cmd`，编译完成后运行 `build\Shiying.exe`。

适用于 Windows 10 / 11，需要 .NET Framework 4.8 或更高的 4.x 版本。读取主页、核对网页版画质或从公开网页补取文章正文时，需要 Chrome 或 Edge。

1. 在抖音点 **分享 → 复制链接**，整段文案可以保留。
2. 在拾映按 <kbd>Ctrl</kbd> + <kbd>V</kbd>，确认保存位置。首次使用默认存入「下载」文件夹。
3. 点 **识别并保存**。单条作品会直接保存，主页链接会先打开作品列表。完成后点 **打开所在文件夹** 查看结果。

| 想做什么 | 怎么选 | 会得到什么 |
| --- | --- | --- |
| 保存长文章 | 粘贴单条作品分享文案，无需切换格式 | UTF-8 文本，或含正文和插图的 ZIP |
| 日常保存高清图片和实况 | **推荐保存** ＋ **全部**（默认） | 静态图为 JPEG 或 PNG，保留实况视频，动态 WebP 转 GIF |
| 保留平台提供的文件 | **原样保存** ＋ **全部** | MP4 或 MOV 视频，图文 ZIP 里可能有 WebP |
| 让图片更容易打开 | **兼容格式** → **自动** | 静态 WebP 转为 PNG，动态 WebP 转为 GIF |
| 只保存图文里的照片 | **仅图片** | 按发布顺序编号的图片，跳过独立视频片段 |
| 只保留实况项 | **仅实况** | 平台标明的实况照片及可获得的动态片段 |
| 将普通 MOV 保存为 MP4 | **兼容格式** | 用本机 FFmpeg 尝试转封装，不重新编码 |

[图片格式怎么选](docs/guide.md#formats)　·　[实况片段怎么找](docs/guide.md#live)　·　[MOV 转 MP4](docs/guide.md#mov)

<a id="batch"></a>
## 从博主主页挑选作品

例如，想从主页第 **16 至 20** 条中挑选图文，可以这样操作。

1. 粘贴主页链接，点 **识别并保存**。首次最多预览 15 条，无需登录。
2. 点 **加载更多 → 自定义序号**，填入 `16` 和 `20`，点 **读取作品**。也可以直接选 **全部作品**。
3. 有条目标为 **待核验** 时，可先点 **核验类型**。切换到 **图文**，点 **全选当前列表**。若还想保存含实况照片的作品，切换到 **实况** 再选一次。
4. 核对底部已选数量后点 **下载所选**。同一组里有普通照片和实况照片时，整条作品只计入「实况」。

下方动图沿用 1.9.6 的演示数据，展示选择序号范围与勾选的过程。[查看 1.9.8 的分类与计数说明](docs/guide.md#types)

[![1.9.6 示例数据演示主页批量保存。第 16 至 20 条中有两条图文，分别是第 17 条和第 20 条。](docs/images/walkthrough.gif)](docs/screenshots.md#walkthrough)

**切换筛选条件会保留之前的勾选。** 如果只想下载当前结果，先点「清空选择」，再点「全选当前列表」。也可以按 <kbd>Ctrl</kbd> + <kbd>F</kbd> 搜索标题或作品号。

- 抖音要求登录或验证时，拾映才打开专用网页。完成后自动继续读取所选范围。网络异常时可重试，已经读到的作品和勾选会保留。
- 读取列表和核验类型都不会自动保存作品。实际可读数量取决于平台返回的内容。「文字」与「其他」可用于查找作品，暂不保证能下载。单条保存失败时，批量任务会继续处理下一条。
- 已经有多个作品网址？可直接粘贴多行完整作品直链，或[导入 UTF-8 文本清单](docs/guide.md#post-list)。拾映会按作品号去重。

## 程序界面

| 选择保存格式 | 搜索和勾选作品 |
| :---: | :---: |
| [![兼容格式，可选 JPEG、PNG 或自动，也可限定只保存实况项](docs/images/09-compatible.png)](docs/images/09-compatible.png) | [![筛选并勾选文章](docs/images/20-articles.png)](docs/images/20-articles.png) |

[查看全部 24 张界面截图 →](docs/screenshots.md)　上方的保存格式示例来自 1.9.6，文章筛选示例来自 1.9.7。可对照查看 [1.9.8 的作品选择窗口](docs/screenshots.md#types) 和 [1.9.9 的主窗口与失败清单](docs/screenshots.md#retry)。

## 实况照片和画质

图文按作品分别打包。平台单独提供照片和动态片段时，拾映用相同的序号配对，例如 `002.png` 和 `002.mp4`。它们会一起保存在 ZIP 内。若视频已嵌在照片里，建议使用 **原样保存 ＋ 全部** 保留整份文件。[查看压缩包示例](docs/guide.md#gallery)

| 下载完成 | 核对每张图和实况片段 |
| :---: | :---: |
| [![图文保存结果](docs/images/15-quality-result.png)](docs/images/15-quality-result.png) | [![画质详情](docs/images/16-quality.png)](docs/images/16-quality.png) |

拾映在后台比较公开页面提供的可用版本，跳过已知带水印的地址。比较多个文件会增加下载耗时和流量，ZIP 里只保留选中的文件。平台可能已压缩或转码，无法保证取得作者上传前的原文件。画面里已有的文字和标记会保留。

## 隐私与使用范围

- 请只保存自己创作或已获授权的公开作品。直播、私密、付费、需要登录才能播放或加密的作品不支持。
- 拾映在本机识别链接，访问抖音及其媒体服务器。无需填写 Cookie。加载更多主页作品时可使用专用登录。勾选登录复查后，拾映还会在后台访问相应的公开图文，抖音可能记录访问。登录失效时仍按公开结果保存。
- 专用浏览器资料保存在 `%LOCALAPPDATA%\Shiying\DouyinBrowser`，与日常浏览器分开。共用 Windows 账户时，用完请点主窗口右上角的 **清除登录**。[查看本机登录说明](docs/guide.md#login)

## 开发与测试

项目使用 C# 和 WPF。可在仓库根目录用 PowerShell 构建程序并运行离线测试。

```powershell
.\build.cmd
.\test.cmd
```

[源码结构、构建依赖与测试方法 →](docs/development.md)
