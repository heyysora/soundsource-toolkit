using System.IO;

namespace SoundSource;

/// <summary>
/// Checks <see cref="SafeFile"/> and the two saves that go through it, in a folder of its
/// own: nothing here touches the real settings file.
/// </summary>
public static class SafeFileSelfTest
{
    /// <summary>SoundSource --safefile</summary>
    public static int Run()
    {
        void W(string s) => Console.WriteLine(s);
        var fails = 0;
        void Check(string what, bool ok, string detail = null)
        {
            W($"  {(ok ? "ok  " : "FAIL")}  {what}" + (detail is null ? "" : $"   {detail}"));
            if (!ok) fails++;
        }

        var dir = Path.Combine(Path.GetTempPath(), "ss-safefile-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var file = Path.Combine(dir, "sub", "a.json");
            SafeFile.WriteAllText(file, "one");
            Check("writes a new file, making its folder", File.ReadAllText(file) == "one");

            SafeFile.WriteAllText(file, "two", keepBackup: true);
            Check("replaces it whole", File.ReadAllText(file) == "two");
            Check("and keeps the previous one as .bak when asked", File.ReadAllText(file + ".bak") == "one");

            var left = Directory.GetFiles(Path.GetDirectoryName(file)!).Select(Path.GetFileName).ToList();
            Check("leaves no temporary file behind", left.All(n => !n.EndsWith(".tmp")), string.Join(", ", left));

            var bom = File.ReadAllBytes(file);
            Check("writes UTF-8 without a byte-order mark", bom.Length == 3 && bom[0] == (byte)'t', bom.Length.ToString());

            var aside = SafeFile.SetAside(file);
            Check("a file that cannot be read is copied aside", aside is not null && File.ReadAllText(aside) == "two", aside);

            W("");
            W("projects");
            var proj = Path.Combine(dir, "p.sndsrc");
            var p = Project.New();
            p.Name = "first";
            p.Save(proj);
            p.Name = "second";
            p.Save();
            Check("a project saves and reads back", Project.Load(proj).Name == "second");
            Check("the save before it is kept as .bak", Project.Load(proj + ".bak").Name == "first");

            File.WriteAllText(proj, "{ this is not json");
            string message = null;
            try { Project.Load(proj); } catch (InvalidDataException ex) { message = ex.Message; }
            Check("an unreadable project says so, and names the backup",
                  message is not null && message.Contains("p.sndsrc.bak"), message);
        }
        catch (Exception ex)
        {
            Check("ran without throwing", false, ex.Message);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }

        W("");
        W(fails == 0 ? "ALL CHECKS PASSED" : $"{fails} CHECK(S) FAILED");
        return fails == 0 ? 0 : 1;
    }
}
