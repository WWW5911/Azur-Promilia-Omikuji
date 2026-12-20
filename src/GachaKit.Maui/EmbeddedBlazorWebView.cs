using System.Reflection;
using Microsoft.AspNetCore.Components.WebView.Maui;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Primitives;

namespace GachaKit.Maui;

/// <summary>
/// Serves the page from <c>webroot/</c> resources inside assemblies. A single-file publish leaves web files
/// beside the exe, where the extracted app cannot find them. Assemblies are searched in order, so the game's
/// own files replace the framework's of the same name.
/// </summary>
public sealed class EmbeddedBlazorWebView : BlazorWebView
{
    private const string Prefix = "webroot/";
    private static readonly List<Assembly> Sources = [typeof(GachaKit.App.Services.GachaAppState).Assembly];

    /// <summary>Searched before the assemblies already added.</summary>
    public static void AddSource(Assembly assembly)
    {
        lock (Sources)
        {
            if (!Sources.Contains(assembly))
            {
                Sources.Insert(0, assembly);
            }
        }
    }

    public override IFileProvider CreateFileProvider(string contentRootDir) => new WebRootProvider();

    private sealed class WebRootProvider : IFileProvider
    {
        public IFileInfo GetFileInfo(string subpath)
        {
            var name = Prefix + subpath.TrimStart('/', '\\').Replace('\\', '/');
            lock (Sources)
            {
                foreach (var assembly in Sources)
                {
                    var file = new WebRootFile(assembly, name);
                    if (file.Exists)
                    {
                        return file;
                    }
                }
            }
            return new NotFoundFileInfo(name);
        }

        public IDirectoryContents GetDirectoryContents(string subpath) => NotFoundDirectoryContents.Singleton;

        public IChangeToken Watch(string filter) => NullChangeToken.Singleton;
    }

    private sealed class WebRootFile(Assembly assembly, string resource) : IFileInfo
    {
        private readonly long _length = ReadLength(assembly, resource);

        public bool Exists => _length >= 0;
        public long Length => _length;
        public string? PhysicalPath => null;
        public string Name => Path.GetFileName(resource);
        public DateTimeOffset LastModified => DateTimeOffset.MinValue;
        public bool IsDirectory => false;

        public Stream CreateReadStream() =>
            assembly.GetManifestResourceStream(resource) ?? throw new FileNotFoundException(resource);

        private static long ReadLength(Assembly assembly, string name)
        {
            using var stream = assembly.GetManifestResourceStream(name);
            return stream?.Length ?? -1;
        }
    }
}
