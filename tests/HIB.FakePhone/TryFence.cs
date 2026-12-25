using HIB.Core.Assistant;
namespace HIB.FakePhone;
public class TryFence(ITestOutputHelper o)
{
    [Fact]
    public void Look()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");
        var root = Directory.CreateTempSubdirectory("tryfence").FullName;
        var docs = Path.Combine(root, "documents"); Directory.CreateDirectory(docs);
        var folders = new Dictionary<string, string> { ["Documents"] = docs };
        const string W = "[Console]::Out.WriteLine(", ps = "%SystemRoot%\\System32\\WindowsPowerShell\\v1.0\\powershell.exe -NoLogo -NoProfile -NonInteractive ";
        void Go(string what, string line) { var r = new ScriptFence().Try(line, folders); o.WriteLine($"## {what}: exit {r.Exit} late {r.Late}\n{r.Text}\n"); }
        string load = "try { Import-Module Microsoft.PowerShell.Utility -ErrorAction Stop; " + W + "'loaded') } catch { " + W + "$_.Exception.ToString()); " + W + "$_.FullyQualifiedErrorId) }";
        Go("env", ps + "-Command " + W + "$env:PSModulePath); " + W + "$PSVersionTable.PSVersion); " + W + "$ExecutionContext.SessionState.LanguageMode); " + W + "[IO.Directory]::GetDirectories($PSHOME + '\\Modules').Length)");
        Go("load", ps + "-Command " + load);
        Go("load, bypass", ps + "-ExecutionPolicy Bypass -Command " + load);
        Go("load by path", ps + "-Command " + load.Replace("Import-Module Microsoft.PowerShell.Utility", "Import-Module ($PSHOME + '\\Modules\\Microsoft.PowerShell.Utility\\Microsoft.PowerShell.Utility.psd1')"));
        Go("dll", ps + "-Command " + load.Replace("Import-Module Microsoft.PowerShell.Utility", "Import-Module -Assembly ([Reflection.Assembly]::Load('Microsoft.PowerShell.Commands.Utility, Version=3.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35'))"));
        Go("out-string after bypass", ps + "-ExecutionPolicy Bypass -Command " + W + "(1,2 -join '+' | Out-String)); Get-ChildItem $env:DOCUMENTS; Get-Date");
        Go("icacls", "icacls %SystemRoot%\\System32\\WindowsPowerShell\\v1.0\\Modules\\Microsoft.PowerShell.Utility & dir %SystemRoot%\\System32\\WindowsPowerShell\\v1.0\\Modules\\Microsoft.PowerShell.Utility");
    }
}
