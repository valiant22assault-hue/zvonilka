#!/bin/bash
# Сборка «Звонилки» для Windows. Библиотеки WebView2 — 1.0.1518.46: последние, что работают на Windows 7 и 8
# (на Windows 10 и 11 тоже работают). Новее не ставить.
cd /c/zvbuild/desktop || exit 1
MSYS_NO_PATHCONV=1 /c/Windows/Microsoft.NET/Framework64/v4.0.30319/csc.exe /nologo /codepage:65001 /target:winexe /optimize+ \
  "/out:${1:-Zvonilka.exe}" /win32icon:icon.ico /r:Microsoft.Web.WebView2.Core.dll /r:Microsoft.Web.WebView2.WinForms.dll \
  /r:System.Web.Extensions.dll /r:System.Net.Http.dll /r:Microsoft.CSharp.dll \
  /resource:Microsoft.Web.WebView2.Core.dll /resource:Microsoft.Web.WebView2.WinForms.dll \
  /resource:WebView2Loader.x64.dll /resource:WebView2Loader.x86.dll /resource:WebView2Loader.arm64.dll \
  /resource:index.html,page.html ZvonilkaDesktop.cs RemoteInput.cs LocalHelper.cs HelpWindows.cs AutoUpdate.cs
