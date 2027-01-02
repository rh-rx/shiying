@echo off
setlocal
pushd "%~dp0"
set "fw=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319"
if not exist "%fw%\csc.exe" set "fw=%SystemRoot%\Microsoft.NET\Framework\v4.0.30319"
set "common=/nologo /codepage:65001 /target:exe /r:System.IO.Compression.dll /r:System.Web.Extensions.dll /r:%fw%\WPF\WindowsBase.dll /r:%fw%\WPF\PresentationCore.dll /r:%fw%\System.Xaml.dll"
set "core=src\Profile.cs src\LoginStorage.cs src\ProfileData.cs src\Batch.cs src\PostList.cs src\PostVerifier.cs src\Downloader.cs src\Article.cs src\Gallery.cs src\Quality.cs src\PublicGallery.cs src\PhotoFormat.cs src\ImageExport.cs src\AnimatedWebP.cs src\Remux.cs src\Links.cs src\Mp4.cs src\PageParser.cs src\Transport.cs"
"%fw%\csc.exe" %common% /out:tests\Mp4Tests.exe src\Mp4.cs tests\Mp4Tests.cs
if errorlevel 1 goto :failed
tests\Mp4Tests.exe tests\sample.mp4
if errorlevel 1 goto :failed
"%fw%\csc.exe" %common% /out:tests\ParserTests.exe src\PageParser.cs tests\ParserTests.cs
if errorlevel 1 goto :failed
tests\ParserTests.exe
if errorlevel 1 goto :failed
"%fw%\csc.exe" %common% /out:tests\IntegrationTests.exe %core% tests\IntegrationTests.cs
if errorlevel 1 goto :failed
tests\IntegrationTests.exe
if errorlevel 1 goto :failed
"%fw%\csc.exe" %common% /out:tests\ArticleTests.exe %core% tests\ArticleTests.cs
if errorlevel 1 goto :failed
tests\ArticleTests.exe
if errorlevel 1 goto :failed
"%fw%\csc.exe" %common% /out:tests\PhotoFormatTests.exe src\PhotoFormat.cs tests\PhotoFormatTests.cs
if errorlevel 1 goto :failed
tests\PhotoFormatTests.exe
if errorlevel 1 goto :failed
"%fw%\csc.exe" %common% /out:tests\PhotoParserTests.exe src\PageParser.cs tests\PhotoParserTests.cs
if errorlevel 1 goto :failed
tests\PhotoParserTests.exe
if errorlevel 1 goto :failed
"%fw%\csc.exe" %common% /out:tests\GalleryTests.exe %core% tests\GalleryTests.cs
if errorlevel 1 goto :failed
tests\GalleryTests.exe
if errorlevel 1 goto :failed
"%fw%\csc.exe" %common% /out:tests\ImageExportTests.exe %core% tests\ImageExportTests.cs
if errorlevel 1 goto :failed
tests\ImageExportTests.exe
if errorlevel 1 goto :failed
"%fw%\csc.exe" %common% /out:tests\AnimatedWebPTests.exe %core% tests\AnimatedWebPTests.cs
if errorlevel 1 goto :failed
tests\AnimatedWebPTests.exe
if errorlevel 1 goto :failed
"%fw%\csc.exe" %common% /out:tests\SourceTests.exe %core% tests\SourceTests.cs
if errorlevel 1 goto :failed
tests\SourceTests.exe
if errorlevel 1 goto :failed
"%fw%\csc.exe" %common% /out:tests\ProfileTests.exe %core% tests\ProfileTests.cs
if errorlevel 1 goto :failed
tests\ProfileTests.exe
if errorlevel 1 goto :failed
"%fw%\csc.exe" %common% /out:tests\VerificationTests.exe %core% tests\VerificationTests.cs
if errorlevel 1 goto :failed
tests\VerificationTests.exe
if errorlevel 1 goto :failed
"%fw%\csc.exe" %common% /out:tests\BatchTests.exe %core% tests\BatchTests.cs
if errorlevel 1 goto :failed
tests\BatchTests.exe
if errorlevel 1 goto :failed
"%fw%\csc.exe" %common% /out:tests\PostListTests.exe %core% tests\PostListTests.cs
if errorlevel 1 goto :failed
tests\PostListTests.exe
if errorlevel 1 goto :failed
"%fw%\csc.exe" %common% /r:"%fw%\WPF\PresentationFramework.dll" /resource:src\RetryWindow.xaml,RetryWindow.xaml /main:RetryWindowTests /out:tests\RetryWindowTests.exe %core% src\RetryWindow.cs tests\RetryWindowTests.cs
if errorlevel 1 goto :failed
tests\RetryWindowTests.exe
if errorlevel 1 goto :failed
"%fw%\csc.exe" %common% /r:"%fw%\WPF\PresentationFramework.dll" /resource:src\Main.xaml,Main.xaml /resource:src\RetryWindow.xaml,RetryWindow.xaml /resource:src\Picker.xaml,Picker.xaml /resource:src\RangeWindow.xaml,RangeWindow.xaml /main:OfflineUI /out:tests\OfflineUI.exe %core% src\App.cs src\RetryWindow.cs src\Folders.cs src\Picker.cs src\RangeWindow.cs tests\OfflineUI.cs
if errorlevel 1 goto :failed
tests\OfflineUI.exe
if errorlevel 1 goto :failed
"%fw%\csc.exe" %common% /r:"%fw%\WPF\PresentationFramework.dll" /resource:src\Main.xaml,Main.xaml /resource:src\RetryWindow.xaml,RetryWindow.xaml /resource:src\Picker.xaml,Picker.xaml /resource:src\RangeWindow.xaml,RangeWindow.xaml /main:RetryFlowTests /out:tests\RetryFlowTests.exe %core% src\App.cs src\RetryWindow.cs src\Folders.cs src\Picker.cs src\RangeWindow.cs tests\RetryFlowTests.cs
if errorlevel 1 goto :failed
tests\RetryFlowTests.exe
if errorlevel 1 goto :failed
"%fw%\csc.exe" %common% /r:"%fw%\WPF\PresentationFramework.dll" /resource:src\Picker.xaml,Picker.xaml /resource:src\RangeWindow.xaml,RangeWindow.xaml /main:PickerPagingTests /out:tests\PickerPagingTests.exe %core% src\Picker.cs src\RangeWindow.cs tests\PickerPagingTests.cs
if errorlevel 1 goto :failed
tests\PickerPagingTests.exe
if errorlevel 1 goto :failed
"%fw%\csc.exe" %common% /out:tests\LoginStorageTests.exe %core% tests\LoginStorageTests.cs
if errorlevel 1 goto :failed
tests\LoginStorageTests.exe
if errorlevel 1 goto :failed
echo All offline tests passed.
popd
exit /b 0
:failed
popd
exit /b 1

