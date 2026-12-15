# HoloMahjong English patcher source

This directory contains the Windows installer and launcher source for public preview v0.1.0-preview.3 for HoloMahjong 1.1.0.

- SetupForm.cs handles the setup window, install confirmation, and launch arguments.
- TranslationInstall.cs verifies the local game and applies the translation package. Upgrades copy the English client's saved directory into staging before replacing the old installation.
- CachedBundleDelta.cs reconstructs the localized bundles from the official local cache and applies range deltas to local catalog and settings files. The expanded bundle limit is 192 MiB.
- setup.manifest is the Windows application manifest.
- The two package manifests contain file paths, install modes, and checksums for the current package and its legacy migration path.

The source builds with the Windows .NET Framework C# compiler. Compiling requires only the files in this directory and the compiler. Running the installer requires the separate translation payload and the supported game install and cache.

## License

The patcher source code and its build documentation are available under the [MIT No Attribution License](LICENSE) (`MIT-0`).

## Build on Windows

Run this in PowerShell from this directory. The output is HoloMahjong English Setup.exe.

~~~powershell
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$flags = @(
    '/nologo', '/target:winexe', '/platform:x64', '/optimize+',
    '/win32manifest:setup.manifest',
    '/reference:System.Drawing.dll', '/reference:System.Windows.Forms.dll',
    '/reference:System.Web.Extensions.dll',
    '/resource:package-manifest.json,PackageManifest',
    '/resource:legacy-package-manifest.json,LegacyPackageManifest',
    '/out:HoloMahjong English Setup.exe'
)
& $csc @flags SetupForm.cs TranslationInstall.cs CachedBundleDelta.cs
~~~

The compiler can generate a different PE timestamp and .NET module ID each time. The published executable's SHA-256 is `59dc5d45e5d5918ab68c68ab014718f710840e2602f7a344cbf43ceed530930d`.
