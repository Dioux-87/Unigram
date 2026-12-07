//
// Ghost fork: motori di traduzione alternativi a quello di Telegram.
// Distributed under the GNU General Public License v3.0.
//

using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Telegram.Common;
using Telegram.Td.Api;

namespace Telegram.Services
{
    public enum TranslationProvider
    {
        /// <summary>
        /// I server di Telegram (TranslateText/TranslateMessageText). Conserva la formattazione.
        /// </summary>
        Telegram = 0,

        /// <summary>
        /// Endpoint pubblico di Google. Nessuna chiave.
        /// </summary>
        Google = 1,

        /// <summary>
        /// Endpoint pubblico di Yandex. Nessuna chiave.
        /// </summary>
        Yandex = 2,

        /// <summary>
        /// Microsoft Translator tramite il token che il browser Edge richiede da solo.
        /// </summary>
        Microsoft = 3
    }

    /// <summary>
    /// Chiama i motori esterni. Restituisce null quando il motore non risponde, così chi chiama
    /// puo' ripiegare su Telegram invece di mostrare un errore.
    /// </summary>
    /// <remarks>
    /// Solo testo: entita' (grassetto, link, spoiler) non sopravvivono al passaggio, esattamente
    /// come gia' succede con la traduzione di Telegram, dove il commento nel codice dice
    /// "Entities are lost!!!".
    /// </remarks>
    internal static class TranslationEngine
    {
        // Un messaggio lungo non sta in una URL ne' in una richiesta: si spezza e si ricuce.
        private const int MaxChunkLength = 3500;

        private static readonly HttpClient _client = CreateClient();

        private static HttpClient CreateClient()
        {
            var client = new HttpClient
            {
                Timeout = TimeSpan.FromSeconds(20)
            };

            // Su UWP la richiesta parte in due tempi con Expect: 100-continue, che alcuni di
            // questi endpoint non gestiscono e lasciano la chiamata appesa fino al timeout.
            client.DefaultRequestHeaders.ExpectContinue = false;

            return client;
        }

        public static async Task<FormattedText> TranslateAsync(TranslationProvider provider, FormattedText text, string toLanguage)
        {
            var source = text?.Text;
            if (string.IsNullOrWhiteSpace(source))
            {
                return null;
            }

            var language = TranslateLanguageCodes.For(provider, toLanguage);
            if (string.IsNullOrEmpty(language))
            {
                return null;
            }

            try
            {
                var builder = new StringBuilder();

                foreach (var chunk in Split(source))
                {
                    var translated = provider switch
                    {
                        TranslationProvider.Google => await GoogleAsync(chunk, language),
                        TranslationProvider.Yandex => await YandexAsync(chunk, language),
                        TranslationProvider.Microsoft => await MicrosoftAsync(chunk, language),
                        _ => null
                    };

                    if (string.IsNullOrEmpty(translated))
                    {
                        return null;
                    }

                    builder.Append(translated);
                }

                return builder.Length == 0 ? null : builder.ToString().AsFormattedText();
            }
            catch (Exception ex)
            {
                Logger.Error(ex);
                return null;
            }
        }

        private static IEnumerable<string> Split(string text)
        {
            if (text.Length <= MaxChunkLength)
            {
                yield return text;
                yield break;
            }

            var offset = 0;
            while (offset < text.Length)
            {
                var length = Math.Min(MaxChunkLength, text.Length - offset);

                // Taglia sull'ultimo spazio, così non si spezza una parola a meta'.
                if (offset + length < text.Length)
                {
                    var space = text.LastIndexOf(' ', offset + length - 1, length);
                    if (space > offset + (MaxChunkLength / 2))
                    {
                        length = space - offset + 1;
                    }
                }

                yield return text.Substring(offset, length);
                offset += length;
            }
        }

        // ---------------------------------------------------------------- Google

        /// <summary>
        /// translate.googleapis.com/translate_a/single: l'endpoint che i browser usano.
        /// Risposta: [[["ciao","hello",...]],...] - solo il primo campo di ogni pezzo e' il testo.
        /// </summary>
        private static async Task<string> GoogleAsync(string text, string language)
        {
            var url = string.Format(
                "https://translate.googleapis.com/translate_a/single?client=gtx&sl=auto&tl={0}&dt=t",
                Uri.EscapeDataString(language));

            using var response = await PostAsync(url, text);
            if (response == null)
            {
                return null;
            }

            using var document = JsonDocument.Parse(response);
            var root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() == 0)
            {
                return null;
            }

            var chunks = root[0];
            if (chunks.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var builder = new StringBuilder();
            foreach (var chunk in chunks.EnumerateArray())
            {
                if (chunk.ValueKind == JsonValueKind.Array
                    && chunk.GetArrayLength() > 0
                    && chunk[0].ValueKind == JsonValueKind.String)
                {
                    builder.Append(chunk[0].GetString());
                }
            }

            return builder.Length == 0 ? null : builder.ToString();
        }

        // ---------------------------------------------------------------- Yandex

        /// <summary>
        /// translate.yandex.net/api/v1/tr.json/translate: l'endpoint che usa l'app Android.
        /// Risposta: {"code":200,"lang":"en-it","text":["ciao"]}.
        /// </summary>
        private static async Task<string> YandexAsync(string text, string language)
        {
            var url = "https://translate.yandex.net/api/v1/tr.json/translate?srv=android&format=text";

            using var response = await PostAsync(url, text, ("lang", language));
            if (response == null)
            {
                return null;
            }

            using var document = JsonDocument.Parse(response);
            var root = document.RootElement;

            if (root.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.Number && code.GetInt32() != 200)
            {
                return null;
            }

            if (!root.TryGetProperty("text", out var translations)
                || translations.ValueKind != JsonValueKind.Array
                || translations.GetArrayLength() == 0)
            {
                return null;
            }

            var builder = new StringBuilder();
            foreach (var item in translations.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    builder.Append(item.GetString());
                }
            }

            return builder.Length == 0 ? null : builder.ToString();
        }

        // ------------------------------------------------------------- Microsoft

        /// <summary>
        /// Microsoft Translator, lo stesso servizio che sta dietro Bing. Il token che la pagina di
        /// Edge si fa dare dura pochi minuti, quindi si chiede a ogni traduzione: costa una
        /// richiesta in piu' ma non c'e' niente da memorizzare ne' da far scadere.
        /// </summary>
        private static async Task<string> MicrosoftAsync(string text, string language)
        {
            string token;
            try
            {
                using var auth = await _client.GetAsync("https://edge.microsoft.com/translate/auth");
                if (!auth.IsSuccessStatusCode)
                {
                    return null;
                }

                token = (await auth.Content.ReadAsStringAsync()).Trim();
            }
            catch (Exception ex)
            {
                Logger.Error(ex);
                return null;
            }

            if (string.IsNullOrEmpty(token))
            {
                return null;
            }

            var url = string.Format(
                "https://api-edge.cognitive.microsofttranslator.com/translate?from=&to={0}&api-version=3.0",
                Uri.EscapeDataString(language));

            var body = "[{\"Text\":" + JsonSerializer.Serialize(text) + "}]";

            using var request = new HttpRequestMessage(HttpMethod.Post, url);
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");

            string payload;
            try
            {
                using var response = await _client.SendAsync(request);
                if (!response.IsSuccessStatusCode)
                {
                    return null;
                }

                payload = await response.Content.ReadAsStringAsync();
            }
            catch (Exception ex)
            {
                Logger.Error(ex);
                return null;
            }

            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() == 0)
            {
                return null;
            }

            if (!root[0].TryGetProperty("translations", out var translations)
                || translations.ValueKind != JsonValueKind.Array
                || translations.GetArrayLength() == 0)
            {
                return null;
            }

            if (!translations[0].TryGetProperty("text", out var value) || value.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            return value.GetString();
        }

        private static async Task<string> PostAsync(string url, string text, params (string Key, string Value)[] fields)
        {
            var body = new StringBuilder();
            body.Append("q=").Append(Uri.EscapeDataString(text));

            foreach (var field in fields)
            {
                body.Append('&').Append(field.Key).Append('=').Append(Uri.EscapeDataString(field.Value));
            }

            try
            {
                using var content = new StringContent(body.ToString(), Encoding.UTF8, "application/x-www-form-urlencoded");
                using var response = await _client.PostAsync(url, content);

                if (!response.IsSuccessStatusCode)
                {
                    Logger.Warning("Translation engine replied " + (int)response.StatusCode + " to " + url);
                    return null;
                }

                return await response.Content.ReadAsStringAsync();
            }
            catch (Exception ex)
            {
                Logger.Error(ex);
                return null;
            }
        }
    }
}
