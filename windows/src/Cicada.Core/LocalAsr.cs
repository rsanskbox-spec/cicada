using System.Net.Http.Headers;
using System.Text.Json;

namespace Cicada;

public sealed class LocalAsr
{
    static readonly HttpClient Shared = Make(null);
    readonly HttpClient http;

    public string? Base { get; init; }
    public string Model { get; init; } = "";
    public string Language { get; init; } = "";
    public bool Enabled => Base is not null && Model.Length > 0;

    public LocalAsr(HttpMessageHandler? handler = null) { http = handler is null ? Shared : Make(handler); }

    static HttpClient Make(HttpMessageHandler? h)
    {
        var c = h is null ? new HttpClient() : new HttpClient(h);
        c.Timeout = TimeSpan.FromSeconds(60);
        return c;
    }

    public static LocalAsr? From(AppSettings s)
    {
        if (!s.AsrLocal) return null;
        var b = AIProvider.CustomBase(s.AsrBase);
        var m = s.AsrModel.Trim();
        if (b is null || m.Length == 0) return null;
        return new LocalAsr { Base = b, Model = m, Language = s.AsrLanguage.Trim() };
    }

    public async Task<(string Text, string? Lang)> Transcribe(byte[] wav, CancellationToken cancel = default)
    {
        if (Base is null) throw new LingException(LingException.Kind.NoKey);
        using var form = new MultipartFormDataContent();
        var audio = new ByteArrayContent(wav);
        audio.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        form.Add(audio, "file", "audio.wav");
        form.Add(new StringContent(Model), "model");
        if (Language.Length > 0 && Language != "auto") form.Add(new StringContent(Language), "language");
        HttpResponseMessage res;
        try { res = await http.PostAsync(new Uri(new Uri(Base), "audio/transcriptions"), form, cancel); }
        catch (OperationCanceledException) { throw new LingException(LingException.Kind.Timeout); }
        catch (Exception) { throw new LingException(LingException.Kind.Network); }
        using (res)
        {
            var status = (int)res.StatusCode;
            if (status is 401 or 403) throw new LingException(LingException.Kind.InvalidKey, status);
            if (status == 429) throw new LingException(LingException.Kind.RateLimited, status);
            if (!res.IsSuccessStatusCode) throw new LingException(LingException.Kind.Http, status);
            var body = await res.Content.ReadAsStringAsync(cancel);
            string? text = null, lang = null;
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    if (doc.RootElement.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String) text = t.GetString();
                    if (doc.RootElement.TryGetProperty("language", out var l) && l.ValueKind == JsonValueKind.String) lang = l.GetString();
                }
            }
            catch (JsonException) { text = body; }
            return ((text ?? "").Trim(), lang);
        }
    }

    public static string? MapLanguage(string? reported)
    {
        var s = (reported ?? "").Trim().ToLowerInvariant();
        if (s.Length == 0) return null;
        var code = s switch
        {
            "russian" => "ru", "english" => "en", "chinese" => "zh-CN", "japanese" => "ja", "korean" => "ko",
            "spanish" => "es", "french" => "fr", "german" => "de", "portuguese" => "pt", _ => "",
        };
        if (code.Length > 0) return code;
        var norm = Languages.Normalize(s, "");
        return norm.Length > 0 ? norm : null;
    }

    public static string GuessLanguage(string text)
    {
        int ru = 0, latin = 0, cjk = 0, kana = 0, hangul = 0;
        foreach (var c in text)
        {
            if (c is >= '\u0400' and <= '\u04FF') ru++;
            else if (c is >= '\u3040' and <= '\u30FF') { kana++; cjk++; }
            else if (c is >= '\u4E00' and <= '\u9FFF') cjk++;
            else if (c is >= '\uAC00' and <= '\uD7AF') hangul++;
            else if (char.IsLetter(c) && c < 128) latin++;
        }
        if (kana > 0) return "ja";
        if (hangul > 0) return "ko";
        if (cjk > ru && cjk > latin) return "zh-CN";
        if (ru > latin) return "ru";
        return "en";
    }
}
