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
        const string W = "[Console]::Out.WriteLine(";
        var exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"System32\WindowsPowerShell\v1.0\powershell.exe");
        void Go(string what, string code, string more = "") { var r = new ScriptFence().Try($"!\"{exe}\" -NoLogo -NoProfile -NonInteractive {more} -Command \"{code}\"", folders); o.WriteLine($"## {what}: exit {r.Exit} late {r.Late}\n{r.Text}\n"); }
        string Load(string how) => "try { " + how + " -ErrorAction Stop; " + W + "'loaded'); " + W + "(1 | Out-String)) } catch { $e=$_.Exception; while ($e) { " + W + "$e.GetType().FullName + ': ' + $e.Message); $e=$e.InnerException }; " + W + "$_.FullyQualifiedErrorId); " + W + "$_.ScriptStackTrace) }";
        Go("env", W + "$env:PSModulePath); " + W + "$PSVersionTable.PSVersion); " + W + "$ExecutionContext.SessionState.LanguageMode); " + W + "$PSHOME); try { " + W + "[IO.Directory]::GetDirectories($PSHOME + '\\Modules').Length) } catch { " + W + "$_.Exception.Message) }");
        Go("load", Load("Import-Module Microsoft.PowerShell.Utility"));
        Go("load, bypass", Load("Import-Module Microsoft.PowerShell.Utility"), "-ExecutionPolicy Bypass");
        Go("by path", Load("Import-Module ($PSHOME + '\\Modules\\Microsoft.PowerShell.Utility\\Microsoft.PowerShell.Utility.psd1')"));
        Go("dll", Load("Import-Module -Assembly ([Reflection.Assembly]::Load('Microsoft.PowerShell.Commands.Utility, Version=3.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35'))"));
        Go("management dll", Load("Import-Module -Assembly ([Reflection.Assembly]::Load('Microsoft.PowerShell.Commands.Management, Version=3.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35'))"));
        Go("drives", "try { " + W + "($ExecutionContext.SessionState.Drive.GetAll() -join ',')) } catch { " + W + "$_) }; try { " + W + "[IO.Directory]::GetFileSystemEntries('C:\\').Length) } catch { " + W + "$_.Exception.Message) }; " + W + "$ExecutionContext.SessionState.Path.CurrentLocation)");
    }
}
