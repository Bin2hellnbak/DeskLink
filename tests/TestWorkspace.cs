namespace DeskLink;

// One isolated root per test process. Never touch the signed-in user's data.
sealed class TestWorkspace : IDisposable
{
    public static TestWorkspace Instance { get; } = new();
    readonly DirectoryInfo root = Directory.CreateTempSubdirectory("DeskLinkTests-");
    TestWorkspace() {}
    public string Folder(string name) => Path.Combine(root.FullName, name);

    public void Dispose()
    {
        if(root.Exists) root.Delete(recursive:true);
    }
}
