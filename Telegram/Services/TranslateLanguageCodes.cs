//
// Ghost fork: i codici lingua che Telegram usa non sono quelli che i motori esterni
// riconoscono, e i tre motori non concordano nemmeno fra loro.
// Distributed under the GNU General Public License v3.0.
//

using System;
using System.Collections.Generic;

namespace Telegram.Services
{
    internal static class TranslateLanguageCodes
    {
        /// <summary>
        /// Telegram manda "pt-BR" e "zh-hans"; Google vuole "zh-CN" per il cinese semplificato e
        /// rifiuta il trattino in alcuni codici; Yandex vuole "zh" per il cinese e non conosce
        /// "pt-BR"; Microsoft li accetta quasi tutti. Le tre tabelle sotto coprono solo le
        /// differenze: quello che non c'e' passa cosi' com'e'.
        /// </summary>
        private static readonly Dictionary<string, string> _google = new(StringComparer.OrdinalIgnoreCase)
        {
            { "zh-hans", "zh-CN" },
            { "zh-hant", "zh-TW" },
            { "zh", "zh-CN" },
            { "pt-br", "pt" },
            { "no", "no" },
            { "he", "iw" },
            { "jv", "jw" },
            { "fil", "tl" }
        };

        private static readonly Dictionary<string, string> _yandex = new(StringComparer.OrdinalIgnoreCase)
        {
            { "zh-hans", "zh" },
            { "zh-hant", "zh" },
            { "zh-cn", "zh" },
            { "zh-tw", "zh" },
            { "zh", "zh" },
            { "pt-br", "pt" },
            { "he", "he" },
            { "fil", "tl" }
        };

        private static readonly Dictionary<string, string> _microsoft = new(StringComparer.OrdinalIgnoreCase)
        {
            { "zh-hans", "zh-Hans" },
            { "zh-hant", "zh-Hant" },
            { "zh", "zh-Hans" },
            { "he", "he" },
            { "fil", "fil" }
        };

        public static string For(TranslationProvider provider, string language)
        {
            if (string.IsNullOrEmpty(language))
            {
                return null;
            }

            var value = language.Replace('_', '-');

            var map = provider switch
            {
                TranslationProvider.Google => _google,
                TranslationProvider.Yandex => _yandex,
                TranslationProvider.Microsoft => _microsoft,
                _ => null
            };

            if (map != null && map.TryGetValue(value, out var mapped))
            {
                return mapped;
            }

            // "und"/"auto": il motore deve comunque scegliere una lingua di arrivo sensata.
            if (value.Equals("und", StringComparison.OrdinalIgnoreCase)
                || value.Equals("auto", StringComparison.OrdinalIgnoreCase))
            {
                return "en";
            }

            // Google e Yandex vogliono il codice corto, non la variante regionale: "en-GB" -> "en".
            if (provider is TranslationProvider.Google or TranslationProvider.Yandex)
            {
                var split = value.Split('-');
                if (split.Length > 1 && split[0].Length == 2)
                {
                    return split[0];
                }
            }

            return value;
        }

        public static string Name(TranslationProvider provider)
        {
            return provider switch
            {
                TranslationProvider.Google => "Google",
                TranslationProvider.Yandex => "Yandex",
                TranslationProvider.Microsoft => "Microsoft",
                _ => "Telegram"
            };
        }
    }
}
