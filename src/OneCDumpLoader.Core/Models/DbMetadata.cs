namespace OneCDumpLoader.Core.Models;

/// <summary>Параметры существующей БД, которые нужно воспроизвести при пересоздании.</summary>
public sealed record DbMetadata(
    string Name,
    string Encoding,
    string Collate,
    string CType,
    string LocProvider,
    string? IcuLocale,
    string? IcuRules,
    string Owner);
