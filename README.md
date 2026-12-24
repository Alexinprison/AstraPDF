# AstraPDF

Windows x64 离线 PDF 查看器和编辑器，采用 C#、WPF、.NET Framework 4.8 和 PDFium。

**[下载 Windows x64 便携版](https://github.com/Alexinprison/AstraPDF/releases/latest)** · [中文使用说明](使用说明.md) · [English user guide](User%20Guide.md)

在 Releases 的 Assets 中下载 `AstraPDF-1.9.0-win-x64.zip`，完整解压后运行 `AstraPDF.exe`。支持 Windows 10 / 11，需要 .NET Framework 4.8 或更高版本。

可替换页面原有中英文文字，添加批注、导出页面图片，合并、拆分、删除、移动或旋转页面。首次启动使用英文，顶部可切换为简体中文。

## 1.9.0 新功能

单击**审阅**打开工具菜单。用画笔写字、给原文加高亮、下划线、波浪线或删除线，也可以画直线、箭头、矩形、椭圆，添加便笺或在页面上直接显示文本框。保存后可以在其他 PDF 阅读器中查看这些批注。

![审阅菜单和画笔的颜色、粗细设置](docs/review-zh.png)

- 审阅时按 `P` 选画笔，按 `E` 选橡皮擦。一次拖动擦掉多笔后，按 `u` 或 `Ctrl+Z` 一次恢复。按 `Esc` 取消正在绘制的批注。
- 书写时只更新当前页。保存期间可以继续写，后续笔迹在下次保存时写入。
- 按 `Ctrl+Shift+E` 导出当前页为 PNG，图片包含尚未保存的批注。也可从**文档**或**整理页面**菜单导出。

## 阅读和编辑

**默认连续阅读**。新打开的 PDF 可以直接用 `J` / `K` 或滚轮跨页滚动。按 `H` 选中当前页的缩略图，按 `L` 回到连续阅读。单页、双页和连续阅读可在底栏切换，每个标签页独立保留布局。

**标记阅读位置**。例如，读题时按 `ma` 标记当前位置，跳到答案后按 `'a` 回到题目。每个标签页可使用 `a` 到 `z` 共 26 个标记，也可以在书签侧栏添加、跳转和移除。标记在关闭该标签页时清除，PDF 内容不受影响。

**跳页与缩放**。按 `Ctrl+G` 输入页码并回车。输入页码、查找文字或访问标记后，按 `Alt+←` 返回原处。点击底栏百分比可输入精确缩放值。用 `Ctrl+1` 恢复 100%，`Ctrl+2` 适合宽度，`Ctrl+0` 显示整页。

**点击文档内的链接**。在阅读或全屏模式下，单击带链接的目录、脚注或交叉引用即可跳到目标位置。按 `Alt+←` 返回原处，按 `Alt+→` 前进，也可使用鼠标侧键。打开网页前会显示网址并请求确认。

**按书签跳转**。单击左侧栏顶部的书签图标，展开章节并选择标题，即可跳到 PDF 内嵌书签指定的位置。右侧显示当前页码，“—”表示该项没有可跳转的本地页面。

将鼠标悬停在**阅读**、**编辑文字**或**审阅**上可查看操作提示。单击**审阅**选择工具，悬停或单击**整理页面**打开操作菜单。按 `Esc` 收起菜单。

Ctrl+O 可一次选择多份 PDF，在同一个 Windows 窗口中以标签页打开。单击标签或用 Ctrl+Tab、Ctrl+Shift+Tab 切换。每份文档各自保留阅读位置、搜索、修改和撤销记录。再次打开同一路径会选中已有标签。可在窗口内将两份文档并排阅读。Ctrl+W 关闭当前标签。

保存与另存为在后台写入。保存期间可以继续翻页、滚动、搜索和编辑。期间的新修改将在下次保存时写入。

窗口底部缩放控件左边的四个图标依次为单页、双页、连续阅读和全屏阅读。绿色表示当前布局。

![底栏中绿色图标表示已启用连续阅读，右侧的缩放比例可直接编辑](docs/reading-controls.png)

双页按 1–2、3–4 配对，单击任一页即可选中它。在缩略图中用 `J` / `K` 选页。在连续阅读中按 `H` 会恢复先前的单页或双页布局，首次使用时回到单页。

触摸板双指滑动，或按住鼠标右键拖动。Shift + 滚轮横向滚动，Ctrl + 滚轮围绕指针缩放。按 F11 或点击底部全屏图标可隐藏界面，按 Esc 或 F11 退出。

输入页码再按 G 可直接跳页。dd 删除当前页，d12 或 d3-7 后按 Enter 可删除指定页或连续页。按 u 撤销，保存后仍可撤销和重做。

## 构建

在 Windows 上安装支持 .NET Framework 项目的 .NET SDK。本项目使用 Windows .NET SDK 10.0.402 构建并验证。在项目根目录运行以下命令。

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\build.ps1
```

构建完成后，便携包位于 `artifacts/`。首次还原需要获取 .NET Framework 参考程序集。PDFium 负责显示 PDF，qpdf 负责后台写入笔迹和页面变更，并在编辑文字时保留同页的其他绘图指令。两者的 Windows x64 运行库均随便携包提供。[PDFium 来源](vendor/pdfium/ORIGIN.md) · [qpdf 来源](vendor/qpdf/ORIGIN.md)

## 验证

```powershell
dotnet build .\tests\AstraPDF.Tests.csproj -c Release
$testDir = Join-Path $env:TEMP ("AstraPDF-qa-" + [guid]::NewGuid())
& .\tests\bin\Release\net48\AstraPDF.Tests.exe $testDir
& .\tests\bin\Release\net48\AstraPDF.Tests.exe --reader-smoke
```

文档测试使用独立的 PDF 样本，覆盖文字和图形保真、批注绘制、导出、删页、书签、链接、后台保存、撤销及失败回滚。

`--reader-smoke` 在独立的 Windows 桌面启动 WPF 应用，用临时 PDF 和独立设置验证工具菜单、画笔、橡皮擦、批注、保存重开、链接、书签、全屏和并排阅读。它将输入事件直接发给测试窗口，不切换输入桌面，也不移动系统指针。桌面创建或校验失败时，测试退出。日志和截图保存在命令输出的临时目录中。测试仍会占用 CPU 和内存。

### 需要独占前台的可选测试

下面两份脚本会操作当前桌面的窗口和输入设备。正常使用电脑时，请使用上面的 `--reader-smoke`。需要验证真实鼠标滚轮、系统快捷键和多进程打开文件时，可在空闲的 Windows 会话中运行以下脚本。

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\tests\WindowSmoke.ps1 -App .\src\AstraPDF\bin\Release\net48\AstraPDF.exe -ThreePageFixture (Join-Path $testDir "original.pdf")
powershell -NoProfile -ExecutionPolicy Bypass -File .\tests\TabSmoke.ps1 -App .\src\AstraPDF\bin\Release\net48\AstraPDF.exe -FixtureDir $testDir
```

如有用于复现问题的 546 页《PKU离散数学基础slides.pdf》，可运行专门的课件回归测试。它从原件读取数据，将编辑副本写到临时目录，再逐像素对比。

```powershell
$slides = Join-Path $env:USERPROFILE 'Downloads\PKU离散数学基础slides.pdf'
& .\tests\bin\Release\net48\AstraPDF.Tests.exe --course-slides $slides (Join-Path $testDir 'course-slides')
```

## 许可证

AstraPDF 使用 [MIT 许可证](LICENSE)。随附的第三方组件各自遵循其原有许可，详见 [PDFium 许可](vendor/pdfium/licenses) 和 [qpdf 许可](vendor/qpdf/licenses)。
