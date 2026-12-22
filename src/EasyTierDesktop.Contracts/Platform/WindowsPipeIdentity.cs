using System;

namespace EasyTierDesktop.Contracts.Platform;

public static class WindowsPipeIdentity
{
    public const string PipePrefix = @"\\.\pipe\";
    public const string DefaultPipeName = "EasyTierDesktop-Backend";
    public const string PipeNameEnvironmentVariable = "EASYTIER_DESKTOP_PIPE_NAME";

    public static string NormalizePipeName(string pathOrName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pathOrName);
        var trimmed = pathOrName.Trim();
        var name = trimmed.StartsWith(PipePrefix, StringComparison.OrdinalIgnoreCase)
            ? trimmed[PipePrefix.Length..]
            : trimmed;
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Windows pipe name is required.", nameof(pathOrName));
        }

        return name;
    }

    public static string NormalizePipePath(string pathOrName) =>
        PipePrefix + NormalizePipeName(pathOrName);

    public static string DefaultPipePath() => PipePrefix + DefaultPipeName;

    public static string ResolvePipePath(string? socketValue = null, string? pipeNameValue = null)
    {
        if (!string.IsNullOrWhiteSpace(socketValue))
        {
            return NormalizePipePath(socketValue);
        }

        if (!string.IsNullOrWhiteSpace(pipeNameValue))
        {
            return NormalizePipePath(pipeNameValue);
        }

        return DefaultPipePath();
    }
}
