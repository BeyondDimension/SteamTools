using System.Text.RegularExpressions;
using System.Security.Cryptography;

namespace BD.WTTS.Client.Tools.Publish.Helpers;

sealed class NsisInstaller
{
    readonly string appFiles;
    readonly string compiler;
    readonly string template;

    internal NsisInstaller(string buildDirectory, string? makensis = null)
    {
        buildDirectory = Path.GetFullPath(buildDirectory);
        appFiles = Path.Combine(buildDirectory, "AppCode", "Steampp");
        var project = Path.Combine(appFiles, "app", "SteamPP_setup.nsi");
        if (!File.Exists(project))
            throw new FileNotFoundException(string.Format(ToolStrings.Get("MissingNsisBuild"), project), project);

        compiler = makensis is null ? Path.Combine(buildDirectory, "NSIS", "makensis.exe") : Path.GetFullPath(makensis);
        if (!File.Exists(compiler))
            throw new FileNotFoundException("The NSIS-Build compiler was not found.", compiler);
        template = File.ReadAllText(project);
    }

    internal void Build(string archive, string output, string version, bool compactNativeX64 = false)
    {
        var script = template
            .Replace("${{ Steam++_Company }}", AssemblyInfo.Company)
            .Replace("${{ Steam++_Copyright }}", AssemblyInfo.Copyright)
            .Replace("${{ Steam++_ProductName }}", AssemblyInfo.Trademark)
            .Replace("${{ Steam++_ExeName }}", "Steam++.exe")
            .Replace("${{ Steam++_Version }}", version)
            .Replace("${{ Steam++_OutPutFileName }}", Path.GetFileName(output))
            .Replace("${{ Steam++_AppFileDir }}", appFiles)
            .Replace("${{ Steam++_7zFilePath }}", archive)
            .Replace("${{ Steam++_7zFileName }}", Path.GetFileName(archive))
            .Replace("${{ Steam++_OutPutFilePath }}", output)
            .Replace("${{ Steam++_UninstFileName }}", Path.Combine(appFiles, "app", "uninst.exe"));

        var temporary = Directory.CreateTempSubdirectory("wtts-nsis-");
        try
        {
            // Keep the checkout read-only and resolve the original skin and includes in place.
            if (compactNativeX64)
            {
                script = UseCompactIcons(script);
                script = AddCompactExtraction(script, archive, temporary.FullName);
            }
            var scriptPath = Path.Combine(temporary.FullName, "SteamPP_setup.nsi");
            File.WriteAllText(scriptPath, script);
            var start = new ProcessStartInfo(compiler)
            {
                UseShellExecute = false,
                WorkingDirectory = Path.Combine(appFiles, "app"),
            };
            start.ArgumentList.Add("/NOCD");
            start.ArgumentList.Add("/DINSTALL_WITH_NO_NSIS7Z=1");
            start.ArgumentList.Add(scriptPath);
            ProcessHelper.StartAndWaitForExit(start);
        }
        finally
        {
            temporary.Delete(recursive: true);
        }
    }

    string UseCompactIcons(string script)
    {
        // NSIS pads both executable icon groups to the larger of each frame pair.
        // Only substitute the verified lossless pair. Keep custom template icons
        // and the skin's File /oname=logo.ico directives intact.
        const string original = "FF2D4526462BE0AA9CC7517E122AE150B1CF03F3D94D9B71CD1616C096C90182";
        const string compact = "AE69A166D1D3821EF4B69E38EDC30191BC39B12228739D7891FE9D726E0A0BC4";
        var icon = Path.Combine(ProjectUtils.ProjPath, "res", "icons", "app", "v3", "Icon.ico");
        if (!Regex.IsMatch(script, """(?m)^!define\s+INSTALL_ICO\s+"logo\.ico"\s*$""") ||
            !Regex.IsMatch(script, """(?m)^!define\s+UNINSTALL_ICO\s+"uninst\.ico"\s*$""") ||
            !Matches(icon, compact) ||
            !Matches(Path.Combine(appFiles, "app", "logo.ico"), original) ||
            !Matches(Path.Combine(appFiles, "app", "uninst.ico"), original))
            return script;

        var quoted = "\"" + icon.Replace("$", "$$") + "\"";
        return Regex.Replace(script, """(?m)^([ \t]*(?:Icon|UninstallIcon)[ \t]+)"\$\{(?:UN)?INSTALL_ICO\}"(?=[ \t]*\r?$)""",
            match => match.Groups[1].Value + quoted);

        static bool Matches(string path, string expected)
        {
            if (!File.Exists(path)) return false;
            using var file = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(file)) == expected;
        }
    }

    string AddCompactExtraction(string script, string archive, string work)
    {
        // The skin's Run button can start the app before .onInstSuccess. Both silent and
        // interactive installs instead share ExtractFunc, which finishes before the Run button is shown.
        const string include = "!include \"SteamPP_setup.nsh\"";
        var header = File.ReadAllLines(Path.Combine(appFiles, "app", "SteamPP_setup.nsh"));
        var hook = new Regex(@"^([ \t]*Function[ \t]+)ExtractFunc(?=[ \t]*(?:[;#]|$))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var entry = Array.FindIndex(header, line => hook.IsMatch(line));
        if (entry < 0 || !script.Contains(include, StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine("NSIS template has no recognized extraction hook. Keeping ordinary file storage.");
            return script;
        }

        var embedded = UseEmbeddedArchive(header, entry);
        header[entry] = hook.Replace(header[entry], "${1}WttsExtractFunc");
        var compiledHeader = Path.Combine(work, "CompactSetup.nsh");
        using (var writer = new StreamWriter(compiledHeader, false, new UTF8Encoding(true)))
        {
            foreach (var line in header)
                writer.WriteLine(line);
            writer.WriteLine("Function ExtractFunc");
            writer.WriteLine("Call WttsExtractFunc");
            writer.WriteLine("Push $0");
            writer.WriteLine("SetOutPath \"$INSTDIR\"");
            var paths = new List<string>();
            foreach (var file in ICompressedPackageCommand.ReadArchiveFileNames(archive))
            {
                // Only literal product binaries present in this archive may enter the elevated command.
                var path = file.Replace('/', '\\');
                if (path is @"Steam++.exe" or @"modules\Accelerator\Steam++.Accelerator.exe" ||
                    Regex.IsMatch(path, @"\Anative\\win-x64\\[a-zA-Z0-9_.+-]+\.dll\z", RegexOptions.CultureInvariant))
                {
                    paths.Add($"\"{path}\"");
                }
            }
            // Leave room for the system directory in the NSIS 2 command buffer.
            var joined = string.Join(' ', paths);
            if (paths.Count > 1 && joined.Length <= 640)
                WriteCompact(joined);
            else
                foreach (var path in paths)
                    WriteCompact(path);
            writer.WriteLine("Pop $0");
            writer.WriteLine("FunctionEnd");

            void WriteCompact(string arguments)
            {
                writer.WriteLine($"nsExec::ExecToLog '\"$SYSDIR\\compact.exe\" /C /Q /EXE:LZX {arguments}'");
                writer.WriteLine("Pop $0");
            }
        }
        var generatedInclude = $"!include \"{compiledHeader}\"";
        if (embedded)
        {
            // The 7z plugin recognizes self-extracting archives. Put the verbatim payload first
            // in the NSIS data block, before skins and plugins, so it can open the installer itself.
            script = "SetCompressor /FINAL lzma\nSetCompressorDictSize 4\n" + script;
            generatedInclude = "SetCompress off\nReserveFile \"${INSTALL_7Z_PATH}\"\nSetCompress auto\n" + generatedInclude;
        }
        return script.Replace(include, generatedInclude, StringComparison.OrdinalIgnoreCase);
    }

    static bool UseEmbeddedArchive(string[] header, int function)
    {
        string[] staged =
        [
            "File \"${INSTALL_7Z_PATH}\"",
            "File \"${UNINSTALL_FILENAME}\"",
            "GetFunctionAddress $R9 ExtractCallback",
            "nsis7zU::ExtractWithCallback \"$INSTDIR\\${INSTALL_7Z_NAME}\" $R9",
            "Delete \"$INSTDIR\\${INSTALL_7Z_NAME}\"",
        ];
        var end = Array.FindIndex(header, function + 1, line => line.Trim().Equals("FunctionEnd", StringComparison.OrdinalIgnoreCase));
        if (end < 0)
            return false;
        var start = Array.FindIndex(header, function + 1, end - function - 1, line => line.Trim().Equals(staged[0], StringComparison.OrdinalIgnoreCase));
        if (start < 0 || end - start < staged.Length ||
            !header.Skip(start).Take(staged.Length).Select(line => line.Trim()).SequenceEqual(staged, StringComparer.OrdinalIgnoreCase))
            return false;

        header[start] = string.Empty;
        header[start + 3] = "nsis7zU::ExtractWithCallback \"$EXEPATH\" $R9";
        header[start + 4] = string.Empty;
        return true;
    }
}
