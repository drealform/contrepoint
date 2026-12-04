using System;
using System.Collections.Generic;
using System.IO;

namespace WonderBuild.Presentation.Services;

public static class MimeTypeDetector
{
    private static readonly Dictionary<string, string> ExtensionMap = new(StringComparer.OrdinalIgnoreCase)
    {
        // Images
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".webp"] = "image/webp",
        [".gif"] = "image/gif",
        [".bmp"] = "image/bmp",
        [".svg"] = "image/svg+xml",

        // Text & Code
        [".cs"] = "text/plain",
        [".ts"] = "text/plain",
        [".js"] = "text/plain",
        [".json"] = "application/json",
        [".xml"] = "application/xml",
        [".xaml"] = "application/xml",
        [".axaml"] = "application/xml",
        [".html"] = "text/html",
        [".css"] = "text/css",
        [".md"] = "text/markdown",
        [".txt"] = "text/plain",
        [".csv"] = "text/csv",
        [".py"] = "text/plain",
        [".rs"] = "text/plain",
        [".go"] = "text/plain",
        [".sql"] = "text/plain",
        [".sh"] = "text/plain",
        [".yaml"] = "text/plain",
        [".yml"] = "text/plain",

        // Binary Documents
        [".pdf"] = "application/pdf"
    };

    public static string Detect(string fileName, ReadOnlySpan<byte> headerBytes = default)
    {
        // 1. Sniff magic bytes for binary image formats if available
        if (headerBytes.Length >= 8)
        {
            if (headerBytes[0] == 0x89 && headerBytes[1] == 0x50 && headerBytes[2] == 0x4E && headerBytes[3] == 0x47)
                return "image/png";

            if (headerBytes[0] == 0xFF && headerBytes[1] == 0xD8 && headerBytes[2] == 0xFF)
                return "image/jpeg";

            // WebP reads bytes 8..11, so it needs a 12-byte header; a shorter RIFF header falls back to the extension.
            if (headerBytes.Length >= 12 &&
                headerBytes[0] == 0x52 && headerBytes[1] == 0x49 && headerBytes[2] == 0x46 && headerBytes[3] == 0x46 &&
                headerBytes[8] == 0x57 && headerBytes[9] == 0x45 && headerBytes[10] == 0x42 && headerBytes[11] == 0x50)
                return "image/webp";

            if (headerBytes[0] == 0x47 && headerBytes[1] == 0x49 && headerBytes[2] == 0x46)
                return "image/gif";

            if (headerBytes[0] == 0x25 && headerBytes[1] == 0x50 && headerBytes[2] == 0x44 && headerBytes[3] == 0x46)
                return "application/pdf";
        }

        // 2. Resolve via file extension
        string ext = Path.GetExtension(fileName);
        if (!string.IsNullOrWhiteSpace(ext) && ExtensionMap.TryGetValue(ext, out var mappedMime))
        {
            return mappedMime;
        }

        return "application/octet-stream";
    }
}