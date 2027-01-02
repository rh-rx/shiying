@echo off
setlocal
pushd "%~dp0"
set "fw=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319"
if not exist "%fw%\csc.exe" set "fw=%SystemRoot%\Microsoft.NET\Framework\v4.0.30319"
if not exist "build" mkdir "build"
"%fw%\csc.exe" /nologo /codepage:65001 /optimize+ /target:winexe /platform:anycpu /win32icon:src\Shiying.ico /win32manifest:src\app.manifest /out:build\Shiying.exe /resource:src\Main.xaml,Main.xaml /resource:src\RetryWindow.xaml,RetryWindow.xaml /resource:src\Picker.xaml,Picker.xaml /resource:src\RangeWindow.xaml,RangeWindow.xaml /r:"%fw%\WPF\PresentationFramework.dll" /r:"%fw%\WPF\PresentationCore.dll" /r:"%fw%\WPF\WindowsBase.dll" /r:"%fw%\System.Xaml.dll" /r:System.IO.Compression.dll /r:System.Web.Extensions.dll src\App.cs src\RetryWindow.cs src\Folders.cs src\Picker.cs src\RangeWindow.cs src\Profile.cs src\LoginStorage.cs src\ProfileData.cs src\Batch.cs src\PostList.cs src\PostVerifier.cs src\Downloader.cs src\Article.cs src\Gallery.cs src\Quality.cs src\PublicGallery.cs src\PhotoFormat.cs src\ImageExport.cs src\AnimatedWebP.cs src\Remux.cs src\Links.cs src\Mp4.cs src\PageParser.cs src\Transport.cs
if errorlevel 1 goto :failed
echo OK: build\Shiying.exe
popd
exit /b 0
:failed
echo Build failed. Requires Windows and .NET Framework 4.8.
popd
exit /b 1

