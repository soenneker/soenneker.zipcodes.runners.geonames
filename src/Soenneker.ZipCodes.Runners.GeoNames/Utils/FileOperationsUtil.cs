using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Soenneker.Utils.Directory.Abstract;
using Soenneker.Utils.File.Abstract;
using Soenneker.ZipCodes.Runners.GeoNames.Utils.Abstract;

namespace Soenneker.ZipCodes.Runners.GeoNames.Utils;

/// <inheritdoc cref="IFileOperationsUtil" />
public sealed class FileOperationsUtil : IFileOperationsUtil
{
    private readonly ILogger<FileOperationsUtil> _logger;
    private readonly IFileUtil _fileUtil;
    private readonly IDirectoryUtil _directoryUtil;

    public FileOperationsUtil(ILogger<FileOperationsUtil> logger, IFileUtil fileUtil, IDirectoryUtil directoryUtil)
    {
        _logger = logger;
        _fileUtil = fileUtil;
        _directoryUtil = directoryUtil;
    }

    public async ValueTask<string> BuildZipCodeGeometryFile(string zipFilePath, CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Extracting GeoNames ZIP code data from {ZipFilePath}...", zipFilePath);

        string workingDirectory = await _directoryUtil.CreateTempDirectory(cancellationToken);
        string resultFilePath = Path.Combine(workingDirectory, Constants.FileName);

        await using FileStream zipStream = _fileUtil.OpenRead(zipFilePath);
        await using var archive = new ZipArchive(zipStream, ZipArchiveMode.Read);

        ZipArchiveEntry? sourceEntry = archive.GetEntry(Constants.SourceFileName);

        if (sourceEntry == null)
            throw new FileNotFoundException($"Could not find {Constants.SourceFileName} in GeoNames ZIP file", Constants.SourceFileName);

        await using Stream sourceStream = await sourceEntry.OpenAsync(cancellationToken);
        using var reader = new StreamReader(sourceStream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);

        await using FileStream resultStream = _fileUtil.OpenWrite(resultFilePath);
        await using var writer = new StreamWriter(resultStream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        var lineNumber = 0;
        var written = 0;
        var skipped = 0;
        var columns = new Range[12];
        char[] output = new char[128];

        using var rows = new GeoNamesRowReader(reader);
        while (await rows.Read(cancellationToken) is { } line)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lineNumber++;

            if (line.Span.IsWhiteSpace())
                continue;

            ReadOnlySpan<char> row = line.Span;
            if (row.Split(columns, '\t') < 11)
                throw new InvalidDataException($"Unexpected GeoNames format at line {lineNumber}. Expected at least 11 tab-delimited columns.");

            ReadOnlySpan<char> zipCode = row[columns[1]];
            ReadOnlySpan<char> city = row[columns[2]];
            ReadOnlySpan<char> state = row[columns[4]];
            ReadOnlySpan<char> latitude = row[columns[9]];
            ReadOnlySpan<char> longitude = row[columns[10]];

            if (state.IsWhiteSpace() && TryGetMilitaryState(zipCode, city, out string militaryCity, out string militaryState))
            {
                city = militaryCity;
                state = militaryState;
            }

            if (zipCode.IsWhiteSpace() || city.IsWhiteSpace() || state.IsWhiteSpace() || latitude.IsWhiteSpace() || longitude.IsWhiteSpace())
            {
                _logger.LogWarning("Skipping GeoNames line {LineNumber} because it is missing required geometry output values", lineNumber);
                skipped++;
                continue;
            }

            int required = zipCode.Length + city.Length + state.Length + latitude.Length + longitude.Length + 4;
            if (output.Length < required)
                output = new char[required];
            if (!output.AsSpan().TryWrite($"{zipCode}\t{city}\t{state}\t{latitude}\t{longitude}", out int charsWritten))
                throw new InvalidDataException($"Unable to format GeoNames line {lineNumber}.");

            await writer.WriteLineAsync(output.AsMemory(0, charsWritten), cancellationToken);
            written++;
        }

        _logger.LogInformation("Wrote {Count} GeoNames ZIP code geometry rows to {ResultFilePath}. Skipped {SkippedCount} rows.", written, resultFilePath,
            skipped);

        return resultFilePath;
    }

    private static bool TryGetMilitaryState(ReadOnlySpan<char> zipCode, ReadOnlySpan<char> city, out string militaryCity, out string militaryState)
    {
        militaryCity = null!;
        militaryState = null!;
        foreach (Range range in city.Split(' '))
        {
            ReadOnlySpan<char> part = city[range].Trim();
            if (part.IsEmpty)
                continue;

            if (militaryCity == null)
            {
                if (part is not ("APO" or "FPO" or "DPO"))
                    return false;
                militaryCity = part is "APO" ? "APO" : part is "FPO" ? "FPO" : "DPO";
                continue;
            }

            militaryState = part switch { "AA" => "AA", "AE" => "AE", "AP" => "AP", _ => null! };
        }

        if (militaryCity == null)
            return false;
        if (militaryState != null)
            return true;

        if (zipCode.StartsWith("09", StringComparison.Ordinal))
            militaryState = "AE";
        else if (zipCode.StartsWith("340", StringComparison.Ordinal))
            militaryState = "AA";
        else if (zipCode.StartsWith("96", StringComparison.Ordinal))
            militaryState = "AP";

        return militaryState != null;
    }
}
