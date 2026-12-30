<p align="center">
  <img src="docs/images/cover.png" width="100%" alt="拾映 1.9.6，Windows 版抖音作品保存工具">
</p>

<p align="center">
  <a href="https://github.com/rh-rx/shiying/releases/download/v1.9.6/Shiying-1.9.6.exe"><strong>下载 Windows 版 1.9.6</strong></a>　·　
  <a href="#start">快速开始</a>　·　
  <a href="#batch">批量保存演示</a>　·　
  <a href="docs/screenshots.md">界面截图</a>　·　
  <a href="docs/guide.md">图文教程</a>　·　
  <a href="docs/guide.md#troubleshooting">常见问题</a>　·　
  <a href="CHANGELOG.md">更新记录</a>
</p>

# 拾映 Shiying

拾映是一款 Windows 桌面工具。粘贴一段抖音分享文案，就能把视频保存到电脑，或将一组图文按顺序打包成 ZIP。想从同一位博主的主页挑几条作品，可以先按序号、类型和标题筛选，再勾选下载。

**1.9.6 默认将静态图片保存为 JPEG 或 PNG。** 图片和实况视频分别比较画质。同尺寸优先直接保留平台提供的 JPEG 或 PNG。在拾映登录过抖音的用户还可以勾选[用已保存的登录复查画质](docs/guide.md#review)。打开[画质详情](docs/guide.md#quality)能看到复查结果和实际保存尺寸。

<a id="start"></a>
## 快速开始

- **直接运行**　下载 [Shiying-1.9.6.exe](https://github.com/rh-rx/shiying/releases/download/v1.9.6/Shiying-1.9.6.exe)，双击即可启动。[离线教程](https://github.com/rh-rx/shiying/releases/download/v1.9.6/Shiying-1.9.6-Guide.html)　·　[截图包](https://github.com/rh-rx/shiying/releases/download/v1.9.6/Shiying-1.9.6-Screenshots.zip)　·　[版本说明与校验清单](https://github.com/rh-rx/shiying/releases/tag/v1.9.6)
- **从源码运行**　完整解压源码包，双击 `build.cmd`，编译完成后运行 `build\Shiying.exe`。

适用于 Windows 10 / 11，需要 .NET Framework 4.8 或更高的 4.x 版本。读取博主主页和核对网页版画质需要 Chrome 或 Edge。

1. 在抖音点 **分享 → 复制链接**，整段文案可以保留。
2. 在拾映按 <kbd>Ctrl</kbd> + <kbd>V</kbd>，确认保存位置。首次使用默认存入「下载」文件夹。
3. 点 **识别并保存**。单条作品会直接保存，主页链接会先打开作品列表。完成后点 **打开所在文件夹** 查看结果。

| 想做什么 | 怎么选 | 会得到什么 |
| --- | --- | --- |
| 日常保存高清图片和实况 | **推荐保存** ＋ **全部**（默认） | 静态图为 JPEG 或 PNG，保留实况视频，动态 WebP 转 GIF |
| 保留平台提供的文件 | **原样保存** ＋ **全部** | MP4 或 MOV 视频，图文 ZIP 里可能有 WebP |
| 让图片更容易打开 | **兼容格式** → **自动** | 静态 WebP 转为 PNG，动态 WebP 转为 GIF |
| 只保存图文里的照片 | **仅图片** | 按发布顺序编号的图片，跳过独立视频片段 |
| 只保留实况项 | **仅实况** | 平台标明的实况照片及可获得的动态片段 |
| 将普通 MOV 保存为 MP4 | **兼容格式** | 用本机 FFmpeg 尝试转封装，不重新编码 |

[图片格式怎么选](docs/guide.md#formats)　·　[实况片段怎么找](docs/guide.md#live)　·　[MOV 转 MP4](docs/guide.md#mov)

<a id="batch"></a>
## 从博主主页挑选作品

例如，想保存主页第 **16 至 20** 条中的所有图文，可以这样操作。

1. 粘贴主页链接，点 **识别并保存**。首次最多预览 15 条，无需登录。
2. 点 **加载更多 → 自定义序号**，填入 `16` 和 `20`，点 **读取作品**。也可以直接选 **全部作品**。
3. 切换到 **图文**，点 **全选当前列表**，核对底部已选数量后点 **下载所选**。

[![使用示例数据演示主页批量保存。第 16 至 20 条中有两条图文，分别是第 17 条和第 20 条。](docs/images/walkthrough.gif)](docs/screenshots.md#walkthrough)

**切换筛选条件会保留之前的勾选。** 如果只想下载当前结果，先点「清空选择」，再点「全选当前列表」。也可以按 <kbd>Ctrl</kbd> + <kbd>F</kbd> 搜索标题或作品号。

- 抖音要求登录或验证时，拾映才打开专用网页。完成后自动继续读取所选范围。网络异常时可重试，已经读到的作品和勾选会保留。
- 读取列表不会下载作品。实际可读数量取决于平台返回的内容。单条保存失败时，批量任务会继续处理下一条。
- 已经有多个作品网址？可直接粘贴多行完整作品直链，或[导入 UTF-8 文本清单](docs/guide.md#post-list)。拾映会按作品号去重。

## 程序界面

| 选择保存格式 | 搜索和勾选作品 |
| :---: | :---: |
| [![兼容格式，可选 JPEG、PNG 或自动，也可限定只保存实况项](docs/images/09-compatible.png)](docs/images/09-compatible.png) | [![从作品列表中勾选视频和图文](docs/images/07-profile.png)](docs/images/07-profile.png) |

[查看全部 16 张界面截图 →](docs/screenshots.md)　截图来自拾映 1.9.6，使用本地演示数据。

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
