//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.Threading.Tasks;
using Telegram.Common;
using Telegram.Native;
using Telegram.Td;
using Telegram.Td.Api;
using Telegram.ViewModels;

namespace Telegram.Services
{
    public interface ITranslateService : IService
    {
        bool CanTranslateText(string text, bool entireChat = false);
        bool CanTranslateText(FormattedText text, bool entireChat = false);

        bool CanTranslate(string language, bool entireChat);

        Task<Object> TranslateAsync(long chatId, long messageId, string toLanguage, string tone);
        Task<Object> TranslateAsync(string text, string toLanguage, string tone);
        Task<Object> TranslateAsync(FormattedText text, string toLanguage, string tone);

        bool Translate(MessageViewModel message, string toLanguage);
        bool Summarize(MessageViewModel message, string toLanguage);
    }

    public partial class TranslateService : ServiceBase, ITranslateService, IHandle
    {
        private const string LANG_UND = "und";
        private const string LANG_AUTO = "auto";
        private const string LANG_LATN = "latn";

        public TranslateService(IClientService clientService, ISettingsService settings, IEventAggregator aggregator)
            : base(clientService, settings, aggregator)
        {
            aggregator.Subscribe<UpdateMessageContent>(this, Handle)
                .Subscribe<UpdateDeleteMessages>(Handle);
        }

        /// <summary>
        /// Ghost fork: "Traduci intera chat" senza Premium.
        /// Se l'utente ha attivato la traduzione automatica delle chat, la traduzione
        /// avviene localmente su ogni messaggio ricevuto, senza dipendere da
        /// premium account e senza cambiare lo stato di lettura della chat.
        /// </summary>
        public bool GhostAutoTranslateEnabled => Settings.Translate.Chats;

        /// <summary>
        /// Ghost fork: il motore scelto dall'utente. Telegram e' il default e conserva la
        /// formattazione; gli altri tre mandano il testo a un servizio esterno e lo riportano
        /// indietro come testo semplice.
        /// </summary>
        public TranslationProvider Provider => (TranslationProvider)Settings.Translate.Provider;

        private void Handle(UpdateMessageContent update)
        {
            if (_translations.TryRemove(new TranslatedKey(update.ChatId, update.MessageId), out _))
            {
                Aggregator.Publish(new UpdateMessageTranslatedText(update.ChatId, update.MessageId, null));
            }

            if (_summaries.TryRemove(new TranslatedKey(update.ChatId, update.MessageId), out _))
            {
                Aggregator.Publish(new UpdateMessageSummarizedText(update.ChatId, update.MessageId, null));
            }
        }

        private void Handle(UpdateDeleteMessages update)
        {
            if (!update.FromCache)
            {
                return;
            }

            foreach (var messageId in update.MessageIds)
            {
                if (_translations.TryRemove(new TranslatedKey(update.ChatId, messageId), out _))
                {
                    Aggregator.Publish(new UpdateMessageTranslatedText(update.ChatId, messageId, null));
                }

                if (_summaries.TryRemove(new TranslatedKey(update.ChatId, messageId), out _))
                {
                    Aggregator.Publish(new UpdateMessageSummarizedText(update.ChatId, messageId, null));
                }
            }
        }

        public static string LanguageName(string locale)
        {
            return LanguageName(locale, out _);
        }

        public static string LanguageName(string locale, out bool rtl)
        {
            if (locale == null || locale.Equals(LANG_UND) || locale.Equals(LANG_AUTO))
            {
                rtl = false;
                return null;
            }

            var split = locale.Split('-');
            var latin = split.Length > 1 && string.Equals(split[1], LANG_LATN, StringComparison.OrdinalIgnoreCase);

            var culture = new CultureInfo(split[0]);
            rtl = culture.TextInfo.IsRightToLeft && !latin;

            var displayName = LocaleService.Current.GetString("TranslateLanguage" + split[0].ToUpper());
            if (displayName.Length > 0)
            {
                return displayName;
            }

            return culture.DisplayName;
        }

        public bool CanTranslateText(FormattedText text, bool entireChat = false)
        {
            if (text == null)
            {
                return false;
            }

            return CanTranslateText(text.Text, entireChat);
        }

        public bool CanTranslateText(string text, bool entireChat = false)
        {
            if (string.IsNullOrEmpty(text))
            {
                return false;
            }

            var language = LanguageIdentification.IdentifyLanguage(text);
            return CanTranslate(language, entireChat);
        }

        public bool CanTranslate(string language, bool entireChat)
        {
            // Ghost fork: la traduzione dell'intera chat non richiede Premium.
            // I gate originali restano attivi solo per la traduzione manuale.
            var allowed = (entireChat && GhostAutoTranslateEnabled)
                || (entireChat ? ClientService.TranslateMessages : ClientService.TranslateChats);

            // Ghost fork: se la lingua non e' ancora stata rilevata (null/und) non blocchiamo
            // la barra: verra' nascosta solo quando la lingua nota risulta da non tradurre.
            if (!allowed)
            {
                return false;
            }

            if (string.IsNullOrEmpty(language) || string.Equals(language, LANG_UND, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            var split = language.Split('-');
            var exclude = Settings.Translate.DoNot;

            if (entireChat)
            {
                exclude.Add(Settings.Translate.To);
                exclude.Add(LANG_UND);
            }

            foreach (var item in exclude)
            {
                var args = item.Split('_');
                if (string.Equals(args[0], split[0], StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            return true;
        }

        public Task<Object> TranslateAsync(string text, string toLanguage, string tone)
        {
            return TranslateAsync(text.AsFormattedText(), toLanguage, tone);
        }

        public async Task<Object> TranslateAsync(FormattedText text, string toLanguage, string tone)
        {
            // Ghost fork: con un motore esterno si prova quello per primo, e solo se non risponde
            // si ripiega su Telegram. Cosi' impostare un motore non puo' rendere muta la
            // traduzione quando il servizio e' irraggiungibile.
            //
            // 13.4: il testo passa da PageBlockHelper.GetMessageText, che toglie le entita' che un
            // messaggio non puo' portare. Il motore esterno riceve lo stesso testo ripulito, cosi'
            // i due rami traducono la stessa cosa.
            var message = PageBlockHelper.GetMessageText(text);

            if (Provider != TranslationProvider.Telegram)
            {
                var translated = await TranslationEngine.TranslateAsync(Provider, message, toLanguage);
                if (translated != null)
                {
                    return translated;
                }

                Logger.Warning("Translation engine " + Provider + " returned nothing, falling back to Telegram.");
            }

            return await ClientService.SendAsync(new TranslateText(message, toLanguage, tone));
        }

        public async Task<Object> TranslateAsync(long chatId, long messageId, string toLanguage, string tone)
        {
            if (Provider != TranslationProvider.Telegram)
            {
                // Un motore esterno lavora sul testo, quindi il messaggio va prima richiesto:
                // e' una richiesta in piu' rispetto a TranslateMessageText, che lo prende da solo.
                var message = await ClientService.SendAsync(new GetMessage(chatId, messageId));
                if (message is Message value && value.Content is MessageText content)
                {
                    var translated = await TranslationEngine.TranslateAsync(Provider, content.Text, toLanguage);
                    if (translated != null)
                    {
                        return translated;
                    }
                }

                Logger.Warning("Translation engine " + Provider + " returned nothing, falling back to Telegram.");
            }

            return await ClientService.SendAsync(new TranslateMessageText(chatId, messageId, toLanguage, tone));
        }

        private readonly ConcurrentDictionary<TranslatedKey, TranslatedMessage> _translations = new();
        private readonly ConcurrentDictionary<TranslatedKey, TranslatedMessage> _summaries = new();

        public bool Translate(MessageViewModel message, string toLanguage)
        {
            if (message.IsOutgoing || string.IsNullOrEmpty(message.Text?.Text))
            {
                return false;
            }

            var key = new TranslatedKey(message.ChatId, message.Id/*, toLanguage*/);

            if (_translations.TryGetValue(key, out var value))
            {
                if (toLanguage == value.ToLanguage)
                {
                    if (value.Result != null)
                    {
                        message.TranslatedText = value.Result;
                    }

                    message.TranslatedText ??= new MessageTranslateResultPending();
                    return false;
                }
            }

            string text;
            if (message.Content is MessageRichMessage richMessage)
            {
                text = richMessage.Message.ToPlainText();
            }
            else
            {
                text = message.Text.Text;
            }

            if (CanTranslateText(text, true))
            {
                message.TranslatedText = new MessageTranslateResultPending();

                // Ghost fork: se l'utente ha scelto un motore esterno, la bolla passa da li'.
                // Stesso formato di risposta del ramo Telegram, cosi' chi disegna non cambia.
                if (Provider != TranslationProvider.Telegram)
                {
                    _translations[key] = new TranslatedMessage(toLanguage, null);

                    TranslateExternalAsync(text.AsFormattedText(), toLanguage, result =>
                    {
                        _translations[key] = new TranslatedMessage(toLanguage, result);

                        if (message.TranslatedText is MessageTranslateResultPending)
                        {
                            message.TranslatedText = result;
                            Aggregator.Publish(new UpdateMessageTranslatedText(message.ChatId, message.Id, result));
                        }
                    });

                    return true;
                }

                Function function = message.Content is MessageRichMessage
                    ? new TranslateMessageRichMessage(message.ChatId, message.Id, toLanguage, string.Empty)
                    : new TranslateMessageText(message.ChatId, message.Id, toLanguage, string.Empty);

                _translations[key] = new TranslatedMessage(toLanguage, null);
                ClientService.Send(function, handler =>
                {
                    MessageTranslateResult result;
                    if (handler is FormattedText text)
                    {
                        if (string.IsNullOrWhiteSpace(text.Text))
                        {
                            result = new MessageTranslateResultError();
                        }
                        else
                        {
                            // Entities are lost!!!
                            text = ClientEx.MergeEntities(text, ClientEx.GetTextEntities(text.Text));

                            var styled = TextStyleRun.GetText(text);
                            result = new MessageTranslateResultText(toLanguage, styled);
                        }
                    }
                    else if (handler is RichMessage richMessage)
                    {
                        result = new MessageTranslateResultRichMessage(toLanguage, richMessage);
                    }
                    else
                    {
                        result = new MessageTranslateResultError();
                    }

                    _translations[key] = new TranslatedMessage(toLanguage, result);

                    // Only dispatch the update if still pending
                    if (message.TranslatedText is MessageTranslateResultPending)
                    {
                        message.TranslatedText = result;
                        Aggregator.Publish(new UpdateMessageTranslatedText(message.ChatId, message.Id, result));
                    }
                });

                return true;
            }

            message.TranslatedText = null;
            return false;
        }

        /// <summary>
        /// Ghost fork: versione con callback della traduzione esterna, per il ramo inline di
        /// <see cref="Translate"/>. Ripiega sullo stesso handler del ramo Telegram quando il
        /// motore non risponde, così la bolla non resta in "in corso" per sempre.
        /// </summary>
        private async void TranslateExternalAsync(FormattedText text, string toLanguage, Action<MessageTranslateResult> handler)
        {
            var translated = await TranslationEngine.TranslateAsync(Provider, text, toLanguage);

            if (translated == null)
            {
                Logger.Warning("Translation engine " + Provider + " returned nothing inline, falling back to Telegram.");
                handler(new MessageTranslateResultError());
                return;
            }

            var merged = ClientEx.MergeEntities(translated, ClientEx.GetTextEntities(translated.Text));
            handler(new MessageTranslateResultText(toLanguage, TextStyleRun.GetText(merged)));
        }

        public bool Summarize(MessageViewModel message, string toLanguage)
        {
            if (/*message.IsOutgoing ||*/ string.IsNullOrEmpty(message.Text?.Text))
            {
                return false;
            }

            var key = new TranslatedKey(message.ChatId, message.Id/*, toLanguage*/);

            if (_summaries.TryGetValue(key, out var value))
            {
                if (toLanguage == value.ToLanguage)
                {
                    if (value.Result != null)
                    {
                        message.SummarizedText = value.Result;
                    }

                    message.SummarizedText ??= new MessageTranslateResultPending();
                    return false;
                }
            }

            if (message.CanSummarizeText)
            {
                message.SummarizedText = new MessageTranslateResultPending();

                _summaries[key] = new TranslatedMessage(toLanguage, null);
                ClientService.Send(new SummarizeMessage(message.ChatId, message.Id, toLanguage, string.Empty), handler =>
                {
                    MessageTranslateResult result;
                    if (handler is FormattedText text)
                    {
                        if (string.IsNullOrWhiteSpace(text.Text))
                        {
                            result = new MessageTranslateResultError();
                        }
                        else
                        {
                            // Entities are lost!!!
                            text = ClientEx.MergeEntities(text, ClientEx.GetTextEntities(text.Text));

                            var styled = TextStyleRun.GetText(text);
                            result = new MessageTranslateResultSummary(styled);
                        }
                    }
                    else
                    {
                        result = new MessageTranslateResultError();
                    }

                    _summaries[key] = new TranslatedMessage(toLanguage, result);

                    // Only dispatch the update if still pending
                    if (message.SummarizedText is MessageTranslateResultPending)
                    {
                        message.SummarizedText = result;
                        Aggregator.Publish(new UpdateMessageSummarizedText(message.ChatId, message.Id, result));
                    }
                });

                return true;
            }

            message.SummarizedText = null;
            return false;
        }

        readonly struct TranslatedKey
        {
            public TranslatedKey(long chatId, long messageId)
            {
                ChatId = chatId;
                MessageId = messageId;
            }

            public readonly long ChatId;
            public readonly long MessageId;

            public bool Equals(TranslatedKey other) => ChatId == other.ChatId && MessageId == other.MessageId;
            public override bool Equals(object obj) => obj is TranslatedKey other && ChatId == other.ChatId && MessageId == other.MessageId;
            public override int GetHashCode() => HashCode.Combine(ChatId, MessageId);

            public static bool operator ==(TranslatedKey left, TranslatedKey right) => left.ChatId == right.ChatId && left.MessageId == right.MessageId;
            public static bool operator !=(TranslatedKey left, TranslatedKey right) => left.ChatId != right.ChatId || left.MessageId != right.MessageId;
        }

        readonly struct TranslatedMessage
        {
            public TranslatedMessage(string toLanguage, MessageTranslateResult result)
            {
                ToLanguage = toLanguage;
                Result = result;
            }

            public readonly string ToLanguage;
            public readonly MessageTranslateResult Result;
        }
    }
}
