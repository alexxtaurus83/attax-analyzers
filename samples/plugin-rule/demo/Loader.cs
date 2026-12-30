using System.IO;

public static class Loader
{
    public static string Read(string path)
    {
        try { return File.ReadAllText(path); }
        catch (IOException) { }

        try { return File.ReadAllText(path + ".bak"); }
        catch (IOException) { /* No backup yet: the first start is not an error. */ }

        return "";
    }
}
