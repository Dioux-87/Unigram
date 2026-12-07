//
// Ghost fork: tema AMOLED come tema installato, non come variante del tema scuro.
// Distributed under the GNU General Public License v3.0.
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Windows.Storage;
using Telegram.Common;
using Telegram.Services.Settings;
using Telegram.Storage;
using Telegram.Td.Api;

namespace Telegram.Services
{
    /// <summary>
    /// Scrive nella cartella <c>themes</c> un tema uguale al tema scuro ma con le superfici nere, e
    /// lo lascia lì: da quel momento è un tema come gli altri.
    /// </summary>
    /// <remarks>
    /// Non tocca l'enum <see cref="TelegramThemeType"/> né la persistenza: un tema da file è già
    /// gestito da tutta l'app (<see cref="ThemeCustomInfo"/>), ha la sua voce nella lista, si
    /// seleziona e si ricorda come qualunque altro. Il file è in formato v2, cioè con l'intestazione
    /// che lo colorizza come il tema scuro e le sole superfici scritte a mano sopra.
    ///
    /// Viene riscritto solo quando cambia la tavolozza: <see cref="Version"/> è nel nome del file, e
    /// la versione vecchia viene cancellata, così nella lista non compaiono due AMOLED.
    /// </remarks>
    internal static class AmoledTheme
    {
        /// <summary>
        /// Alzare questo numero quando cambia la tavolozza: il file viene rigenerato al prossimo
        /// avvio. La versione fa parte del nome, quindi non serve confrontare il contenuto.
        /// </summary>
        private const int Version = 1;

        private const string Name = "AMOLED";

        private static string FileName => $"amoled-v{Version}.tdesktop-theme";

        /// <summary>
        /// Il nome con cui il tema compare nella lista, e con cui lo si riconosce fra gli altri.
        /// </summary>
        public static string ThemeName => Name;

        public static bool IsAmoled(ThemeCustomInfo theme)
        {
            return theme != null && string.Equals(theme.Name, Name, StringComparison.Ordinal);
        }

        /// <summary>
        /// Crea il file se non c'è, e cancella le versioni precedenti. Non lancia: se la cartella non
        /// è scrivibile il tema semplicemente non compare, e il resto dell'app non se ne accorge.
        /// </summary>
        public static async Task InstallAsync()
        {
            try
            {
                var folder = await AppPaths.LocalFolder.CreateFolderAsync("themes", CreationCollisionOption.OpenIfExists);

                // Le versioni precedenti se ne vanno prima di scrivere quella nuova, altrimenti la
                // lista mostrerebbe due temi con lo stesso nome.
                foreach (var existing in await folder.GetFilesAsync())
                {
                    if (existing.Name.StartsWith("amoled-v", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(existing.Name, FileName, StringComparison.OrdinalIgnoreCase))
                    {
                        try
                        {
                            await existing.DeleteAsync();
                        }
                        catch
                        {
                            // Un file in uso: si riproverà al prossimo avvio.
                        }
                    }
                }

                if (System.IO.File.Exists(System.IO.Path.Combine(folder.Path, FileName)))
                {
                    return;
                }

                var file = await folder.CreateFileAsync(FileName, CreationCollisionOption.OpenIfExists);
                await FileItemIO.WriteTextAsync(file, Serialize());
            }
            catch (Exception ex)
            {
                Logger.Error(ex);
            }
        }

        /// <summary>
        /// Il tema in formato v2: intestazione che lo colorizza come il tema scuro di Telegram, poi
        /// le superfici a nero. Solo le chiavi che dipingono qualcosa di grande: bordi, ombre, testo
        /// e stati dei controlli restano quelli del tema scuro, ed è ciò che tiene leggibile una
        /// schermata nera.
        /// </summary>
        private static string Serialize()
        {
            var house = AppearanceSettings.GetHouse(TelegramTheme.Dark);

            var lines = new StringBuilder();

            lines.AppendLine("!");
            lines.AppendLine("name: " + Name);

            // parent: 4 = TelegramTheme.Dark. Il parser rifiuta qualunque altro valore.
            lines.AppendLine("parent: " + (int)TelegramTheme.Dark);

            // base: night -> il tema viene colorizzato come lo scuro, accento compreso. Senza questa
            // riga il file sarebbe un v1, cioè il tema chiaro con qualche colore sopra.
            lines.AppendLine("base: night");

            // L'accento del tema scuro, così il tema nuovo non cambia colore ai pulsanti.
            // L'accento del tema scuro, reso opaco: AccentColor e' un int senza alpha.
            lines.AppendLine(string.Format("accent: #FF{0:X6}", house.AccentColor & 0xFFFFFF));

            if (house.OutgoingMessageFill != null)
            {
                lines.AppendLine("fill: " + TdBackground.ToString(house.OutgoingMessageFill));
            }

            lines.AppendLine("#");

            foreach (var item in Palette)
            {
                lines.AppendLine(string.Format("{0}: #{1:X8}", item.Key, ToHex(item.Value)));
            }

            return lines.ToString();
        }

        private static uint ToHex(Windows.UI.Color color)
        {
            return (uint)((color.A << 24) | (color.R << 16) | (color.G << 8) | color.B);
        }

        /// <summary>
        /// Le superfici. Il nero vero solo dove copre lo schermo intero: le schede, i campi e le bolle
        /// restano appena sopra, altrimenti su un fondo nero non si distinguono più l'una dall'altra.
        /// </summary>
        private static readonly Dictionary<string, Windows.UI.Color> Palette = new()
        {
            // pannelli a schermo intero
            { "ApplicationPageBackgroundThemeBrush", Windows.UI.Color.FromArgb(0xFF, 0x00, 0x00, 0x00) },
            { "PageBackgroundDarkBrush", Windows.UI.Color.FromArgb(0xFF, 0x00, 0x00, 0x00) },
            { "ChatPageBackgroundBrush", Windows.UI.Color.FromArgb(0xFF, 0x00, 0x00, 0x00) },
            { "SystemControlPageBackgroundChromeLowBrush", Windows.UI.Color.FromArgb(0xFF, 0x00, 0x00, 0x00) },
            { "SystemControlBackgroundAltHighBrush", Windows.UI.Color.FromArgb(0xFF, 0x00, 0x00, 0x00) },
            { "SystemControlBackgroundChromeMediumLowBrush", Windows.UI.Color.FromArgb(0xFF, 0x00, 0x00, 0x00) },

            // testate: in App.xaml sono un letterale #2C2C2C, quindi vanno nominate esplicitamente
            { "PageTitleBackgroundBrush", Windows.UI.Color.FromArgb(0xFF, 0x00, 0x00, 0x00) },
            { "PageHeaderBackgroundBrush", Windows.UI.Color.FromArgb(0xFF, 0x00, 0x00, 0x00) },
            { "PageSubHeaderBackgroundBrush", Windows.UI.Color.FromArgb(0xFF, 0x00, 0x00, 0x00) },
            { "PageSubHeaderBackgroundSolidBrush", Windows.UI.Color.FromArgb(0xFF, 0x00, 0x00, 0x00) },
            { "PageSubHeaderBackgroundTranslucentBrush", Windows.UI.Color.FromArgb(0xE6, 0x00, 0x00, 0x00) },

            // superfici sollevate
            { "ContentDialogBackground", Windows.UI.Color.FromArgb(0xFF, 0x0A, 0x0A, 0x0A) },
            { "ContentDialogTopOverlaySolid", Windows.UI.Color.FromArgb(0xFF, 0x0A, 0x0A, 0x0A) },
            { "SolidBackgroundFillColorBaseBrush", Windows.UI.Color.FromArgb(0xFF, 0x0A, 0x0A, 0x0A) },
            { "SolidBackgroundFillColorSecondaryBrush", Windows.UI.Color.FromArgb(0xFF, 0x0A, 0x0A, 0x0A) },
            { "SolidBackgroundFillColorTertiaryBrush", Windows.UI.Color.FromArgb(0xFF, 0x12, 0x12, 0x12) },
            { "LayerFillColorDefaultBrush", Windows.UI.Color.FromArgb(0xFF, 0x12, 0x12, 0x12) },

            // righe delle impostazioni e campi
            { "CardBackgroundFillColorDefaultBrush", Windows.UI.Color.FromArgb(0xFF, 0x0E, 0x0E, 0x0E) },
            { "ControlFillColorDefaultBrush", Windows.UI.Color.FromArgb(0xFF, 0x12, 0x12, 0x12) },
            { "ControlFillColorSecondaryBrush", Windows.UI.Color.FromArgb(0xFF, 0x18, 0x18, 0x18) },
            { "ControlFillColorTertiaryBrush", Windows.UI.Color.FromArgb(0xFF, 0x1E, 0x1E, 0x1E) },
            { "ControlSolidFillColorDefaultBrush", Windows.UI.Color.FromArgb(0xFF, 0x14, 0x14, 0x14) },
            { "SubtleFillColorSecondaryBrush", Windows.UI.Color.FromArgb(0xFF, 0x14, 0x14, 0x14) },

            // separatori
            { "TelegramSeparatorMediumBrush", Windows.UI.Color.FromArgb(0xFF, 0x1F, 0x1F, 0x1F) },
            { "DividerStrokeColorDefaultBrush", Windows.UI.Color.FromArgb(0xFF, 0x26, 0x26, 0x26) },
            { "CardStrokeColorDefaultBrush", Windows.UI.Color.FromArgb(0xFF, 0x26, 0x26, 0x26) },

            // bolle in entrata: #1C2733 era identico al fondo del tema scuro, sparivano già prima
            { "MessageBackgroundIncoming", Windows.UI.Color.FromArgb(0xFF, 0x14, 0x14, 0x14) },
            { "MessageElevationIncoming", Windows.UI.Color.FromArgb(0x29, 0x00, 0x00, 0x00) },
            { "MessageReactionBackgroundIncoming", Windows.UI.Color.FromArgb(0xFF, 0x1C, 0x1C, 0x1C) },
        };
    }
}
