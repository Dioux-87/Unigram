//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Text;
using System.Threading.Tasks;
using Telegram.Storage;
using Telegram.ViewModels;
using Windows.Storage;

namespace Telegram.Services
{
    /// <summary>
    /// Ghost fork, opzioni "spia": salva su disco i messaggi eliminati e le modifiche,
    /// cosi' sopravvivono al riavvio dell'app (a differenza di "Messaggi eliminati
    /// traslucidi", che vive solo in memoria).
    ///
    /// I file stanno in AppPaths.LocalFolder:
    ///   ghost_deleted_messages.log
    ///   ghost_edit_history.log
    ///
    /// Scrittura in append, con un lock: gli handler di TDLib arrivano da thread diversi,
    /// ma le operazioni su file sono asincrone e in ordine.
    /// </summary>
    public static class GhostSpyService
    {
        private const string DeletedFile = "ghost_deleted_messages.log";
        private const string EditedFile = "ghost_edit_history.log";

        private static readonly object _lock = new();
        private static Task _pending = Task.CompletedTask;

        /// <summary>
        /// Testo leggibile del contenuto di un messaggio, o null se non c'e' testo
        /// (foto, sticker, poll...). Non scarichiamo nulla: si salva solo cio' che e' gia' noto.
        /// </summary>
        public static string Describe(MessageViewModel message)
        {
            if (message == null)
            {
                return null;
            }

            try
            {
                var text = message.Text?.Text;
                if (!string.IsNullOrWhiteSpace(text))
                {
                    return text;
                }

                return message.Content?.GetType().Name;
            }
            catch
            {
                return null;
            }
        }

        public static void SaveDeleted(IClientService clientService, long chatId, string chatTitle, long messageId, string text)
        {
            if (!AppSettings.SaveDeletedMessages)
            {
                return;
            }

            var builder = new StringBuilder();
            builder.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            builder.Append(" | eliminato | ");
            builder.Append(chatTitle ?? chatId.ToString());
            builder.Append(" | id ").Append(messageId);
            builder.Append(" | ").AppendLine(text ?? "[senza testo]");

            Append(DeletedFile, builder.ToString());
        }

        public static void SaveEdit(IClientService clientService, long chatId, string chatTitle, long messageId, string before, string after)
        {
            if (!AppSettings.SaveEditHistory)
            {
                return;
            }

            var builder = new StringBuilder();
            builder.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            builder.Append(" | modificato | ");
            builder.Append(chatTitle ?? chatId.ToString());
            builder.Append(" | id ").Append(messageId);
            builder.AppendLine();
            builder.Append("    prima: ").AppendLine(before ?? "[senza testo]");
            builder.Append("    dopo:  ").AppendLine(after ?? "[senza testo]");

            Append(EditedFile, builder.ToString());
        }

        private static void Append(string fileName, string line)
        {
            lock (_lock)
            {
                _pending = _pending.ContinueWith(_ => AppendCore(fileName, line), TaskScheduler.Default);
            }
        }

        private static async Task AppendCore(string fileName, string line)
        {
            try
            {
                var folder = AppPaths.LocalFolder;
                var file = await folder.CreateFileAsync(fileName, CreationCollisionOption.OpenIfExists);

                var existing = string.Empty;
                try
                {
                    existing = await FileItemIO.ReadTextAsync(file);
                }
                catch
                {
                    // file nuovo o illeggibile: si riparte da vuoto
                }

                await FileItemIO.WriteTextAsync(file, existing + line);
            }
            catch
            {
                // La spia non deve mai interrompere l'app.
            }
        }

        /// <summary>Percorso del file dei messaggi eliminati, per mostrarlo all'utente.</summary>
        public static string DeletedPath => System.IO.Path.Combine(AppPaths.LocalPath, DeletedFile);

        /// <summary>Percorso del file della cronologia modifiche.</summary>
        public static string EditedPath => System.IO.Path.Combine(AppPaths.LocalPath, EditedFile);
    }
}
