//
//  Architecture of the music organizer
//
//  Organizer ran by Nicotine+ after file download, and then after the whole folder download finishes
//
//  If a file is specified && is a taggable audio file ->
//      This will only copy files, so they appear in the library, but they'll stay in downloads for the folder handler to finish the organization
//
//      Extract artist (preferably from albumartist, artist if empty), year (extract from date, or year), album, track number (disk number as well if more disks), title
//      COPY!! into libraryPath/<artist>/(<year>) <album>/{if disks > 1}:{<disk_number>.}<track_number> - <title>.<extension> and create directories if they don't exist
//          Example: What I Want remix from disk 2 of zero_one::reloaded from 2020 by The Living Tombstone: libraryPath/The Living Tombstone/(2020) zero_one::reloaded/2.01 - What I Want (Remix).mp3
//
//  If a folder is specified ->
//      Go through files and get files that are NOT taggable audio
//          If it's an image, copy to album directory as cover.jpg (or cover.png if it's a png)
//              If there isn't one in the end, exrtact the first image from the first audio file and save it as cover.<extension>
//          If it's a .lrc or .txt file, match filename with audio files, use the audio naming convention and matched file to copy it into the album directory and delete the original file
//              If the name cannot match perfectly, inform, .Split(' ') the filename and find an audio file that contains the most pieces
//              (don't repeat like: name "What I Want.flac", some random "ant Wa an.lrc", incorrect match "Want" for all three)
//              If there isn't one (multiple winners), inform the user and skip
//          If it's a taggable audio file, copy into album directory if not already there
//          If it's an unknown file, inform the user and skip
//      Verify that all audio files were copied correctly and delete them from the original folder if they were
//      Delete empty directories
//
//  When copying/creating files, make sure directories exist, and if they don't, create them
//      With lyrics files, use the matched audio file's data
//  Inform the user of any collisions, errors and other issues
//

string libraryPath = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
string[] supportedFormats = new string[] { ".mp3", ".flac", ".wav", ".aac", ".ogg", ".m4a" };

bool IsAudioFile(string path) => supportedFormats.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

bool SamePath(string first, string second) => string.Equals(
    Path.TrimEndingDirectorySeparator(Path.GetFullPath(first)),
    Path.TrimEndingDirectorySeparator(Path.GetFullPath(second)),
    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

void ProcessSafely(Action action)
{
    try { action(); }
    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
        or ArgumentException or NotSupportedException or TagLib.CorruptFileException or TagLib.UnsupportedFormatException)
    {
        Console.Error.WriteLine(exception.Message);
        Environment.ExitCode = 1;
    }
}

string SafeName(string? value, string fallback)
{
    string name = string.IsNullOrWhiteSpace(value) ? fallback : value;
    var invalid = Path.GetInvalidFileNameChars();
    name = string.Concat(name.Select(c => invalid.Contains(c) || char.IsControl(c) ? '_' : c)).Trim().TrimEnd('.', ' ');
    if (string.IsNullOrWhiteSpace(name)) name = fallback;
    if (OperatingSystem.IsWindows() && System.Text.RegularExpressions.Regex.IsMatch(
        name.Split('.')[0].TrimEnd(), @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase))
    {
        name = "_" + name;
    }
    return name;
}

bool FilesIdentical(string source, string destination)
{
    using var original = File.OpenRead(source);
    using var copy = File.OpenRead(destination);
    if (original.Length != copy.Length) return false;
    byte[] originalBuffer = new byte[65536], copyBuffer = new byte[65536];
    int count;
    while ((count = original.Read(originalBuffer)) > 0)
    {
        copy.ReadExactly(copyBuffer.AsSpan(0, count));
        if (!originalBuffer.AsSpan(0, count).SequenceEqual(copyBuffer.AsSpan(0, count))) return false;
    }
    return copy.ReadByte() == -1;
}

bool CopyVerified(string source, string destination)
{
    if (SamePath(source, destination))
    {
        Console.WriteLine($"Source and destination are the same: '{source}'. Keeping it.");
        return false;
    }
    if (!File.Exists(destination)) File.Copy(source, destination);
    if (FilesIdentical(source, destination)) return true;
    Console.Error.WriteLine($"Destination differs from '{source}': '{destination}'. Keeping the source.");
    Environment.ExitCode = 1;
    return false;
}

HashSet<string> Words(string path) => System.Text.RegularExpressions.Regex.Matches(
    Path.GetFileNameWithoutExtension(path), @"[\p{L}\p{N}]+")
    .Select(match => match.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);

void DeleteEmptyDirectory(string directoryToDelete)
{
    if (Directory.Exists(directoryToDelete) && !SamePath(directoryToDelete, libraryPath)
        && (File.GetAttributes(directoryToDelete) & FileAttributes.ReparsePoint) == 0)
    {
        if (Directory.GetDirectories(directoryToDelete).Any())
        {
            foreach (var subdirectory in Directory.GetDirectories(directoryToDelete))
            {
                DeleteEmptyDirectory(subdirectory);
            }
        }

        if (!Directory.GetFileSystemEntries(directoryToDelete).Any())
        {
            Directory.Delete(directoryToDelete);
            Console.WriteLine("Deleted empty directory: " + directoryToDelete);
        }
    }
}

string HandleAlbumDirectory(TagLib.Tag tag)
{
    string artist = SafeName(string.IsNullOrWhiteSpace(tag.FirstAlbumArtist) ? tag.FirstPerformer : tag.FirstAlbumArtist, "Unknown Artist");
    string album = SafeName(tag.Album, "Unknown Album");
    if (tag.Year > 0) album = $"({tag.Year}) {album}";
    string albumPath = Path.Combine(libraryPath, artist, album);
    Directory.CreateDirectory(albumPath);
    return albumPath;
}

string HandleFileName(TagLib.Tag tag, string extension)
{
    return (tag.DiscCount > 1 ? $"{tag.Disc:D2}." : "") + $"{tag.Track:D2} - {SafeName(tag.Title, "Unknown Title")}{extension.ToLowerInvariant()}";
}

void HandleAudioFile(string filePath)
{
    using var file = TagLib.File.Create(filePath);
    var tag = file.Tag;
    string albumPath = HandleAlbumDirectory(tag);

    string fileName = HandleFileName(tag, Path.GetExtension(filePath));
    CopyVerified(filePath, Path.Combine(albumPath, fileName));
}

void HandleDirectory(string directoryPath)
{
    foreach (var subdirectory in Directory.GetDirectories(directoryPath))
    {
        if ((File.GetAttributes(subdirectory) & FileAttributes.ReparsePoint) == 0)
            ProcessSafely(() => HandleDirectory(subdirectory));
    }
    var files = Directory.GetFiles(directoryPath);
    if (files.Length == 0)
    {
        DeleteEmptyDirectory(directoryPath);
        return;
    }
    var audioFiles = files.Where(IsAudioFile).ToArray();
    string? albumPath = null;
    foreach (var audioFile in audioFiles)
    {
        ProcessSafely(() =>
        {
            using var firstFile = TagLib.File.Create(audioFile);
            albumPath = HandleAlbumDirectory(firstFile.Tag);
        });
        if (albumPath != null) break;
    }
    if (albumPath == null)
    {
        Console.WriteLine($"No readable supported audio in '{directoryPath}'. Keeping its files.");
        return;
    }

    foreach (var file in files)
    {
        ProcessSafely(() =>
        {
            string extension = Path.GetExtension(file).ToLowerInvariant();
            switch (extension)
            {
                case ".jpg":
                case ".jpeg":
                case ".png":
                    string coverFileName = "cover" + extension;
                    if (CopyVerified(file, Path.Combine(albumPath, coverFileName))) File.Delete(file);
                    break;
                case ".lrc":
                case ".txt":
                case ".ttml":
                    {
                        string lyricsStem = Path.GetFileNameWithoutExtension(file);
                        var exactMatches = audioFiles.Where(f => string.Equals(Path.GetFileNameWithoutExtension(f), lyricsStem,
                            StringComparison.OrdinalIgnoreCase)).ToArray();
                        var pieces = Words(file);
                        var candidates = exactMatches.Length > 0 ? exactMatches : audioFiles;
                        var topMatches = candidates
                            .Select(f => new { File = f, MatchCount = exactMatches.Length > 0 ? 1 : Words(f).Count(p => pieces.Contains(p)) })
                            .OrderByDescending(x => x.MatchCount)
                            .ToList();
                        if (topMatches.Count == 0 || topMatches[0].MatchCount == 0)
                        {
                            Console.WriteLine($"No audio file matches the lyrics file '{file}'. Skipping.");
                            return;
                        }
                        else if (topMatches.Count > 1 && topMatches[0].MatchCount == topMatches[1].MatchCount)
                        {
                            Console.WriteLine($"Multiple audio files match the lyrics file '{file}'. Skipping.");
                            return;
                        }
                        string audioFile = topMatches[0].File;
                        using var matchedAudio = TagLib.File.Create(audioFile);
                        var audioFileTag = matchedAudio.Tag;
                        string newFileName = HandleFileName(audioFileTag, Path.GetExtension(file));
                        string lyricsFilePath = HandleAlbumDirectory(audioFileTag);
                        if (CopyVerified(file, Path.Combine(lyricsFilePath, newFileName))) File.Delete(file);
                        break;
                    }
                default:
                    if (IsAudioFile(file))
                    {
                        HandleAudioFile(file);
                    }
                    else
                    {
                        Console.WriteLine($"Unknown file type '{file}'. Skipping.");
                    }
                    break;
            }
        });
    }

    foreach (var file in audioFiles)
    {
        ProcessSafely(() =>
        {
            using (var originalFile = TagLib.File.Create(file))
            {
                var originalTag = originalFile.Tag;
                string copiedFilePath = Path.Combine(HandleAlbumDirectory(originalTag), HandleFileName(originalTag, Path.GetExtension(file)));
                if (!CopyVerified(file, copiedFilePath)) return;
                string destinationAlbum = Path.GetDirectoryName(copiedFilePath)!;
                if (originalTag.Pictures.Length > 0 && !Directory.EnumerateFiles(destinationAlbum).Any(f =>
                    string.Equals(Path.GetFileNameWithoutExtension(f), "cover", StringComparison.OrdinalIgnoreCase)))
                {
                    string? coverExtension = originalTag.Pictures[0].MimeType.ToLowerInvariant() switch
                    {
                        "image/jpeg" or "image/jpg" => ".jpg",
                        "image/png" => ".png",
                        "image/gif" => ".gif",
                        "image/bmp" => ".bmp",
                        "image/webp" => ".webp",
                        _ => null
                    };
                    if (coverExtension != null)
                    {
                        using var cover = new FileStream(Path.Combine(destinationAlbum, "cover" + coverExtension), FileMode.CreateNew);
                        cover.Write(originalTag.Pictures[0].Data.Data);
                    }
                    else
                    {
                        Console.WriteLine($"Unknown artwork MIME type '{originalTag.Pictures[0].MimeType}' in '{file}'. Skipping extraction.");
                    }
                }
            }
            File.Delete(file);
        });
    }

    DeleteEmptyDirectory(directoryPath);
}


if (args.Length != 2)
{
    Console.WriteLine("Specify either -File or -Directory and a path.");
    Environment.ExitCode = 1;
    return;
}

ProcessSafely(() =>
{
    if (string.Equals(args[0], "-File", StringComparison.OrdinalIgnoreCase))
    {
        if (File.Exists(args[1]))
        {
            string filePath = args[1];
            if (IsAudioFile(filePath))
            {
                HandleAudioFile(filePath);
            }
            else
            {
                Console.WriteLine($"File '{filePath}' is not a supported audio format.");
                Environment.ExitCode = 1;
            }
        }
        else { Console.Error.WriteLine($"File not found: '{args[1]}'."); Environment.ExitCode = 1; }
    }
    else if (string.Equals(args[0], "-Directory", StringComparison.OrdinalIgnoreCase))
    {
        if (Directory.Exists(args[1]))
        {
            string directoryPath = args[1];
            HandleDirectory(directoryPath);
        }
        else { Console.Error.WriteLine($"Directory not found: '{args[1]}'."); Environment.ExitCode = 1; }
    }
    else { Console.Error.WriteLine("Specify either -File or -Directory and a path."); Environment.ExitCode = 1; }
});
