using System;
using System.IO;
using System.Reflection;
using System.Text;

namespace ToolKitHMI.Globals
{
    public static class EmbeddedResourceHelper
    {
        public static string? ReadResourceAsString(string resourceName)
        {
            var assembly = Assembly.GetExecutingAssembly();
            var normalizedName = resourceName.Replace('\\', '.').Replace('/', '.');
            
            var fullName = $"{assembly.GetName().Name}.{normalizedName}";
            using var stream = assembly.GetManifestResourceStream(fullName);
            if (stream != null)
            {
                using var reader = new StreamReader(stream, Encoding.UTF8);
                return reader.ReadToEnd();
            }
            
            using var streamWithoutPrefix = assembly.GetManifestResourceStream(normalizedName);
            if (streamWithoutPrefix != null)
            {
                using var reader = new StreamReader(streamWithoutPrefix, Encoding.UTF8);
                return reader.ReadToEnd();
            }
            
            return null;
        }

        public static byte[]? ReadResourceAsBytes(string resourceName)
        {
            var assembly = Assembly.GetExecutingAssembly();
            var normalizedName = resourceName.Replace('\\', '.').Replace('/', '.');
            
            var fullName = $"{assembly.GetName().Name}.{normalizedName}";
            using var stream = assembly.GetManifestResourceStream(fullName);
            if (stream != null)
            {
                using var ms = new MemoryStream();
                stream.CopyTo(ms);
                return ms.ToArray();
            }
            
            using var streamWithoutPrefix = assembly.GetManifestResourceStream(normalizedName);
            if (streamWithoutPrefix != null)
            {
                using var ms = new MemoryStream();
                streamWithoutPrefix.CopyTo(ms);
                return ms.ToArray();
            }
            
            return null;
        }

        public static bool ResourceExists(string resourceName)
        {
            var assembly = Assembly.GetExecutingAssembly();
            var normalizedName = resourceName.Replace('\\', '.').Replace('/', '.');
            
            var fullName = $"{assembly.GetName().Name}.{normalizedName}";
            if (assembly.GetManifestResourceStream(fullName) != null)
                return true;
            
            return assembly.GetManifestResourceStream(normalizedName) != null;
        }
    }
}