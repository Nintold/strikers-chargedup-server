@echo off
rem Builds Strikers-Bruecke.exe with the C# compiler that is part of Windows
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:exe /optimize+ /r:System.Core.dll "/out:%~dp0Strikers-Bruecke.exe" "%~dp0Bridge.cs"
