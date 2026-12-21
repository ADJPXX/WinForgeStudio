using System.Text;
using System.Text.Json;

namespace WinForge.Core;

/// <summary>Texto de uma máquina de referência. Nenhum campo é um alvo de manutenção da imagem.</summary>
public sealed record InstalledAppEntry(string Kind, string Name, string Identity, string Version, string Publisher);

public sealed record InstalledAppReport(string Format, IReadOnlyList<InstalledAppEntry> Entries,
    IReadOnlyList<string> Warnings)
{
    internal const string CurrentFormat = "WinForge.Apps.v1";
    private const int MaxBytes = 16 * 1024 * 1024;
    private const int MaxText = 512;

    public static Task<InstalledAppReport> LoadAsync(string path, CancellationToken ct) => Task.Run(async () =>
    {
        // O arquivo pode estar em um compartilhamento. Abertura, leitura e análise ficam fora da UI.
        byte[] buffer;
        int length;
        await using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
        {
            long size = stream.Length;
            if (size > MaxBytes) throw new InvalidDataException("O relatório de aplicativos excede 16 MiB.");
            // Nunca ler sem limite, mesmo se o tamanho informado mudar durante a leitura.
            buffer = new byte[(int)size + 1];
            length = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false,
                cancellationToken: ct).ConfigureAwait(false);
            if (length != size)
                throw new InvalidDataException("O tamanho do relatório mudou durante a leitura. Exporte-o novamente.");
        }
        ct.ThrowIfCancellationRequested();
        return Parse(buffer.AsSpan(0, length), ct);
    }, ct);

    private static InstalledAppReport Parse(ReadOnlySpan<byte> data, CancellationToken ct)
    {
        try
        {
            if (data.StartsWith(Encoding.UTF8.Preamble)) data = data[Encoding.UTF8.Preamble.Length..];
            if (data.IsEmpty) throw new InvalidDataException("O arquivo de relatório está vazio.");
            new UTF8Encoding(false, true).GetCharCount(data);
            var reader = new Utf8JsonReader(data, new JsonReaderOptions { MaxDepth = 3 });
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
                throw new InvalidDataException("O relatório deve ser um objeto JSON.");

            string? format = null;
            List<InstalledAppEntry>? entries = null;
            List<string>? warnings = null;
            while (NextField(ref reader) is { } field)
            {
                switch (field)
                {
                    case "Format" when format == null:
                        format = Text(ref reader, field);
                        if (format != CurrentFormat)
                            throw new InvalidDataException("Formato incompatível. Use um relatório WinForge.Apps.v1.");
                        break;
                    case "Entries" when entries == null && reader.TokenType == JsonTokenType.StartArray:
                        entries = [];
                        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                        {
                            ct.ThrowIfCancellationRequested();
                            if (entries.Count == 16384)
                                throw new InvalidDataException("O relatório excede o limite de 16.384 entradas.");
                            entries.Add(ReadEntry(ref reader, entries.Count + 1));
                        }
                        break;
                    case "Warnings" when warnings == null && reader.TokenType == JsonTokenType.StartArray:
                        warnings = [];
                        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                        {
                            if (warnings.Count == 32)
                                throw new InvalidDataException("O relatório excede o limite de 32 avisos.");
                            var warning = Text(ref reader, "Warnings");
                            if (string.IsNullOrWhiteSpace(warning))
                                throw new InvalidDataException("O relatório contém um aviso vazio.");
                            warnings.Add(warning);
                        }
                        break;
                    default:
                        throw new InvalidDataException("Campo desconhecido, repetido ou de tipo incorreto no relatório.");
                }
            }
            ct.ThrowIfCancellationRequested();
            if (reader.Read() || format == null || entries == null || warnings == null)
                throw new InvalidDataException("O relatório deve conter Format, Entries e Warnings.");
            return new(format, entries.AsReadOnly(), warnings.AsReadOnly());
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"JSON inválido na linha {(ex.LineNumber ?? 0) + 1}. Confira o arquivo e sua estrutura.");
        }
        catch (Exception ex) when (ex is DecoderFallbackException or InvalidOperationException)
        {
            throw new InvalidDataException("O relatório contém texto inválido. Exporte o JSON em UTF-8.");
        }
    }

    private static InstalledAppEntry ReadEntry(ref Utf8JsonReader reader, int position)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
            throw new InvalidDataException($"A entrada {position} deve ser um objeto JSON.");
        string? kind = null, name = null, identity = null, version = null, publisher = null;
        while (NextField(ref reader) is { } field)
        {
            switch (field)
            {
                case "Kind" when kind == null: kind = Text(ref reader, field); break;
                case "Name" when name == null: name = Text(ref reader, field); break;
                case "Identity" when identity == null: identity = Text(ref reader, field); break;
                case "Version" when version == null: version = Text(ref reader, field); break;
                case "Publisher" when publisher == null: publisher = Text(ref reader, field); break;
                default: throw new InvalidDataException($"Campo desconhecido ou repetido na entrada {position}.");
            }
        }
        if (kind is not ("Appx" or "Provisioned" or "Start" or "Win32"))
            throw new InvalidDataException($"Origem inválida na entrada {position}. Confira o campo Kind.");
        if (string.IsNullOrWhiteSpace(name) || identity == null || version == null || publisher == null)
            throw new InvalidDataException($"A entrada {position} exige Name, Identity, Version e Publisher e um nome visível.");
        if (kind is "Appx" or "Provisioned" && string.IsNullOrWhiteSpace(identity))
            throw new InvalidDataException($"O pacote da entrada {position} precisa de uma identidade.");
        return new(kind, name, identity, version, publisher);
    }

    private static string? NextField(ref Utf8JsonReader reader)
    {
        if (!reader.Read() || reader.TokenType == JsonTokenType.EndObject) return null;
        // Uma unidade UTF-16 escapada em JSON pode ocupar até seis bytes.
        if (reader.TokenType != JsonTokenType.PropertyName || reader.ValueSpan.Length > 6 * "Publisher".Length)
            throw new InvalidDataException("Nome de campo inválido no relatório.");
        string field = reader.GetString()!;
        if (!reader.Read()) throw new InvalidDataException("Campo sem valor no relatório.");
        return field;
    }

    private static string Text(ref Utf8JsonReader reader, string field)
    {
        if (reader.TokenType != JsonTokenType.String)
            throw new InvalidDataException($"O campo {field} deve conter texto.");
        if (reader.ValueSpan.Length > 6 * MaxText || reader.GetString() is not { Length: <= MaxText } text)
            throw new InvalidDataException($"O campo {field} excede o limite de 512 caracteres.");
        if (text.Any(char.IsControl) || text.Contains('\u2028') || text.Contains('\u2029'))
            throw new InvalidDataException($"O campo {field} contém caracteres de controle.");
        return text;
    }
}
