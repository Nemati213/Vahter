namespace Vahter.Core.Tests.Journal;

/// <summary>Своя папка для одного теста. Удаляет только себя.</summary>
internal sealed class TempFolder : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("Vahter.Tests.");

    public string PathTo(string name) => Path.Combine(_folder.FullName, name);

    public void Dispose() => _folder.Delete(recursive: true);
}
