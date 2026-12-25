using System.Collections.Frozen;
using Nopds.Domain.Text;

namespace Nopds.Infrastructure.Localization;

/// <summary>Server-side UI strings (OPDS feeds, Telegram bot, mail) in en/uk/pl/de.</summary>
public static class ServerStrings
{
    // key → [en, uk, pl, de]
    private static readonly FrozenDictionary<string, string[]> Table = new Dictionary<string, string[]>
    {
        ["catalog"] = ["Catalog", "Каталог", "Katalog", "Katalog"],
        ["libraries"] = ["Libraries", "Бібліотеки", "Biblioteki", "Bibliotheken"],
        ["libraries.desc"] = ["Choose a library", "Оберіть бібліотеку", "Wybierz bibliotekę", "Bibliothek auswählen"],
        ["folders"] = ["By folders", "За каталогами", "Według folderów", "Nach Ordnern"],
        ["folders.desc"] = ["Browse the library folder tree", "Перегляд дерева каталогів", "Przeglądaj drzewo folderów", "Ordnerstruktur durchsuchen"],
        ["titles"] = ["By titles", "За назвами", "Według tytułów", "Nach Titeln"],
        ["titles.desc"] = ["Books in alphabetical order", "Книги за абеткою", "Książki alfabetycznie", "Bücher alphabetisch"],
        ["authors"] = ["By authors", "За авторами", "Według autorów", "Nach Autoren"],
        ["authors.desc"] = ["Authors in alphabetical order", "Автори за абеткою", "Autorzy alfabetycznie", "Autoren alphabetisch"],
        ["series"] = ["By series", "За серіями", "Według serii", "Nach Serien"],
        ["series.desc"] = ["Series in alphabetical order", "Серії за абеткою", "Serie alfabetycznie", "Serien alphabetisch"],
        ["genres"] = ["By genres", "За жанрами", "Według gatunków", "Nach Genres"],
        ["genres.desc"] = ["Books grouped by genre", "Книги за жанрами", "Książki według gatunków", "Bücher nach Genre"],
        ["shelf"] = ["My bookshelf", "Моя книжкова полиця", "Moja półka", "Mein Bücherregal"],
        ["shelf.desc"] = ["Books you downloaded or read", "Книги, які ви завантажили чи читали", "Książki pobrane lub czytane", "Heruntergeladene oder gelesene Bücher"],
        ["shelves"] = ["My shelves", "Мої полиці", "Moje półki", "Meine Regale"],
        ["shelves.desc"] = ["Want to read, reading, finished and your own shelves", "Хочу прочитати, читаю, прочитано і власні полиці", "Do przeczytania, czytane, przeczytane i własne półki", "Leseliste, angefangen, gelesen und eigene Regale"],
        ["status.want"] = ["Want to read", "Хочу прочитати", "Chcę przeczytać", "Möchte ich lesen"],
        ["status.reading"] = ["Reading", "Читаю", "Czytam", "Lese ich gerade"],
        ["status.finished"] = ["Finished", "Прочитано", "Przeczytane", "Gelesen"],
        ["recent"] = ["New books", "Нові надходження", "Nowości", "Neuzugänge"],
        ["recent.desc"] = ["Recently added books", "Нещодавно додані книги", "Ostatnio dodane książki", "Kürzlich hinzugefügte Bücher"],
        ["search"] = ["Search", "Пошук", "Szukaj", "Suche"],
        ["search.books"] = ["Search books", "Пошук книг", "Szukaj książek", "Bücher suchen"],
        ["search.authors"] = ["Search authors", "Пошук авторів", "Szukaj autorów", "Autoren suchen"],
        ["search.series"] = ["Search series", "Пошук серій", "Szukaj serii", "Serien suchen"],
        ["search.books.desc"] = ["Books with “{0}” in the title, authors or series", "Книги з «{0}» у назві, авторах чи серії", "Książki z „{0}” w tytule, autorach lub serii", "Bücher mit „{0}“ in Titel, Autoren oder Serie"],
        ["search.authors.desc"] = ["Authors whose name contains “{0}”", "Автори, ім'я яких містить «{0}»", "Autorzy zawierający „{0}”", "Autoren mit „{0}“"],
        ["search.series.desc"] = ["Series containing “{0}”", "Серії, що містять «{0}»", "Serie zawierające „{0}”", "Serien mit „{0}“"],
        ["found.books"] = ["Books found", "Знайдено книги", "Znalezione książki", "Gefundene Bücher"],
        ["found.authors"] = ["Authors found", "Знайдено авторів", "Znalezieni autorzy", "Gefundene Autoren"],
        ["found.series"] = ["Series found", "Знайдено серії", "Znalezione serie", "Gefundene Serien"],
        ["similar.books"] = ["Nothing found. Similar books", "Нічого не знайдено. Схожі книги", "Nic nie znaleziono. Podobne książki", "Nichts gefunden. Ähnliche Bücher"],
        ["similar.authors"] = ["Nothing found. Similar authors", "Нічого не знайдено. Схожі автори", "Nic nie znaleziono. Podobni autorzy", "Nichts gefunden. Ähnliche Autoren"],
        ["similar.series"] = ["Nothing found. Similar series", "Нічого не знайдено. Схожі серії", "Nic nie znaleziono. Podobne serie", "Nichts gefunden. Ähnliche Serien"],
        ["nothing"] = ["Nothing found", "Нічого не знайдено", "Nic nie znaleziono", "Nichts gefunden"],
        ["lang.0"] = ["All", "Усі", "Wszystkie", "Alle"],
        ["lang.1"] = ["Cyrillic", "Кирилиця", "Cyrylica", "Kyrillisch"],
        ["lang.2"] = ["Latin", "Латиниця", "Alfabet łaciński", "Lateinisch"],
        ["lang.3"] = ["Digits", "Цифри", "Cyfry", "Ziffern"],
        ["lang.9"] = ["Other symbols", "Інші символи", "Inne znaki", "Andere Zeichen"],
        ["author.all"] = ["All books", "Усі книги", "Wszystkie książki", "Alle Bücher"],
        ["author.series"] = ["Books by series", "Книги за серіями", "Książki według serii", "Bücher nach Serien"],
        ["author.noseries"] = ["Books outside series", "Книги поза серіями", "Książki spoza serii", "Bücher ohne Serie"],
        ["author.books"] = ["Books by {0}", "Книги автора {0}", "Książki: {0}", "Bücher von {0}"],
        ["series.books"] = ["Series: {0}", "Серія: {0}", "Seria: {0}", "Serie: {0}"],
        ["genre.books"] = ["Genre: {0}", "Жанр: {0}", "Gatunek: {0}", "Genre: {0}"],
        ["editions"] = ["Other editions ({0})", "Інші видання ({0})", "Inne wydania ({0})", "Andere Ausgaben ({0})"],
        ["editions.title"] = ["Editions", "Видання", "Wydania", "Ausgaben"],
        ["dupes.hide"] = ["Hide duplicates", "Приховати дублікати", "Ukryj duplikaty", "Duplikate ausblenden"],
        ["dupes.show"] = ["Show all editions", "Показати всі видання", "Pokaż wszystkie wydania", "Alle Ausgaben zeigen"],
        ["books.count"] = ["{0} books", "Книг: {0}", "Książek: {0}", "{0} Bücher"],
        ["format"] = ["Format", "Формат", "Format", "Format"],
        ["size"] = ["Size", "Розмір", "Rozmiar", "Größe"],
        ["author"] = ["Author", "Автор", "Autor", "Autor"],
        ["language"] = ["Language", "Мова", "Język", "Sprache"],
        ["date"] = ["Date", "Дата", "Data", "Datum"],
        ["genre"] = ["Genre", "Жанр", "Gatunek", "Genre"],
        ["download"] = ["Download", "Завантажити", "Pobierz", "Herunterladen"],
        ["download.zip"] = ["Download {0} (zip)", "Завантажити {0} (zip)", "Pobierz {0} (zip)", "{0} herunterladen (zip)"],
        ["download.as"] = ["Download as {0}", "Завантажити як {0}", "Pobierz jako {0}", "Als {0} herunterladen"],
        ["next"] = ["Next page", "Наступна сторінка", "Następna strona", "Nächste Seite"],
        ["prev"] = ["Previous page", "Попередня сторінка", "Poprzednia strona", "Vorherige Seite"],
        ["unknown.author"] = ["Unknown author", "Невідомий автор", "Nieznany autor", "Unbekannter Autor"],
        ["tg.welcome"] = [
            "Hi! Send me a book title, an author or a series name and I'll search the library.\n/authors <name> — search authors\n/series <name> — search series\n/books <title> — search books",
            "Привіт! Надішліть назву книги, ім'я автора чи назву серії — і я пошукаю в бібліотеці.\n/authors <ім'я> — пошук авторів\n/series <назва> — пошук серій\n/books <назва> — пошук книг",
            "Cześć! Wyślij tytuł książki, autora lub serię, a przeszukam bibliotekę.\n/authors <nazwisko> — szukaj autorów\n/series <nazwa> — szukaj serii\n/books <tytuł> — szukaj książek",
            "Hallo! Schick mir einen Buchtitel, Autor oder Seriennamen und ich durchsuche die Bibliothek.\n/authors <Name> — Autoren suchen\n/series <Name> — Serien suchen\n/books <Titel> — Bücher suchen"],
        ["tg.denied"] = [
            "Access denied. Link Telegram from the settings page of the library website first.",
            "Доступ заборонено. Спочатку прив'яжіть Telegram на сторінці налаштувань сайту бібліотеки.",
            "Brak dostępu. Najpierw połącz Telegram na stronie ustawień biblioteki.",
            "Zugriff verweigert. Verknüpfe Telegram zuerst in den Einstellungen der Bibliothekswebsite."],
        ["tg.linked"] = [
            "Telegram is now linked to the library account “{0}”.",
            "Telegram прив'язано до облікового запису бібліотеки «{0}».",
            "Telegram jest teraz połączony z kontem biblioteki „{0}”.",
            "Telegram ist jetzt mit dem Bibliothekskonto „{0}“ verknüpft."],
        ["tg.linkExpired"] = [
            "This link has expired or was already used. Open the settings page and create a new one.",
            "Посилання застаріло або вже використане. Відкрийте налаштування й створіть нове.",
            "Ten link wygasł lub został już użyty. Otwórz ustawienia i utwórz nowy.",
            "Dieser Link ist abgelaufen oder wurde bereits verwendet. Öffne die Einstellungen und erstelle einen neuen."],
        ["tg.choose"] = ["What should I search for “{0}”?", "Що шукати за запитом «{0}»?", "Czego szukać dla „{0}”?", "Wonach soll ich für „{0}“ suchen?"],
        ["tg.books"] = ["Books", "Книги", "Książki", "Bücher"],
        ["tg.authors"] = ["Authors", "Автори", "Autorzy", "Autoren"],
        ["tg.series"] = ["Series", "Серії", "Serie", "Serien"],
        ["tg.more"] = ["More »", "Далі »", "Więcej »", "Mehr »"],
        ["tg.all"] = ["Show all »", "Показати всі »", "Pokaż wszystkie »", "Alle anzeigen »"],
        ["tg.followAuthor"] = ["🔔 Follow this author", "🔔 Стежити за автором", "🔔 Obserwuj autora", "🔔 Autor folgen"],
        ["tg.followSeries"] = ["🔔 Follow this series", "🔔 Стежити за серією", "🔔 Obserwuj serię", "🔔 Serie folgen"],
        ["tg.unfollow"] = ["🔕 Unfollow", "🔕 Не стежити", "🔕 Przestań obserwować", "🔕 Nicht mehr folgen"],
        ["tg.followed"] = [
            "You follow this now. New books are listed on the web page; switch on messages by Telegram in its settings.",
            "Ви тепер стежите. Нові книги видно на вебсторінці; повідомлення в Telegram вмикаються в її налаштуваннях.",
            "Obserwujesz. Nowe książki są na stronie internetowej; wiadomości w Telegramie włączysz w jej ustawieniach.",
            "Du folgst jetzt. Neue Bücher stehen auf der Webseite; Nachrichten per Telegram schaltest du dort in den Einstellungen ein."],
        ["tg.unfollowed"] = ["You don't follow this any more.", "Ви більше не стежите.", "Już nie obserwujesz.", "Du folgst dem nicht mehr."],
        ["tg.followTooMany"] = ["You can follow up to {0} authors and series.", "Можна стежити щонайбільше за {0} авторами й серіями.", "Możesz obserwować najwyżej {0} autorów i serii.", "Du kannst höchstens {0} Autoren und Serien folgen."],
        ["following"] = ["New from what you follow", "Нове з того, за чим ви стежите", "Nowości z obserwowanych", "Neues von dem, was du verfolgst"],
        ["news.title"] = ["New books from what you follow: {0}", "Нові книги з того, за чим ви стежите: {0}", "Nowe książki z obserwowanych: {0}", "Neue Bücher von dem, was du verfolgst: {0}"],
        ["news.more"] = ["And {0} more.", "І ще {0}.", "I jeszcze {0}.", "Und {0} weitere."],
        ["news.mail.intro"] = ["New in {0}:", "Нове в «{0}»:", "Nowe w „{0}”:", "Neu in „{0}“:"],
        ["news.mail.all"] = ["All new books:", "Усі нові книги:", "Wszystkie nowe książki:", "Alle neuen Bücher:"],
        ["news.mail.why"] = [
            "You get this mail because you follow authors or series in {0}.",
            "Ви отримали цей лист, бо стежите за авторами чи серіями в «{0}».",
            "Otrzymujesz tę wiadomość, bo obserwujesz autorów lub serie w „{0}”.",
            "Du bekommst diese Mail, weil du in „{0}“ Autoren oder Serien folgst."],
        ["news.mail.stop"] = ["Stop these mails:", "Не надсилати таких листів:", "Nie wysyłaj takich wiadomości:", "Diese Mails abbestellen:"],
        ["news.code.subject"] = ["Your code for {0}", "Ваш код для «{0}»", "Twój kod do „{0}”", "Dein Code für „{0}“"],
        ["news.code"] = [
            "Somebody wants to get news about books from {0} at this address. If that is you, enter this code on the settings page:\n\n{1}\n\nIt is valid for {2} minutes. If it is not you, ignore this mail: nothing more will come.",
            "Хтось хоче отримувати на цю адресу новини про книги з «{0}». Якщо це ви, введіть цей код на сторінці налаштувань:\n\n{1}\n\nВін дійсний {2} хвилин. Якщо це не ви, не зважайте на цей лист: більше нічого не надійде.",
            "Ktoś chce otrzymywać na ten adres wiadomości o książkach z „{0}”. Jeśli to Ty, wpisz ten kod na stronie ustawień:\n\n{1}\n\nJest ważny {2} minut. Jeśli to nie Ty, zignoruj tę wiadomość: nic więcej nie przyjdzie.",
            "Jemand möchte an diese Adresse Neuigkeiten über Bücher aus „{0}“ bekommen. Wenn du das bist, gib diesen Code auf der Einstellungsseite ein:\n\n{1}\n\nEr gilt {2} Minuten. Wenn nicht, ignoriere diese Mail: Es kommt nichts weiter."],
        ["tg.want"] = ["🔖 Want to read", "🔖 Хочу прочитати", "🔖 Chcę przeczytać", "🔖 Möchte ich lesen"],
        ["tg.unwant"] = ["✓ Want to read · remove", "✓ Хочу прочитати · прибрати", "✓ Chcę przeczytać · usuń", "✓ Möchte ich lesen · entfernen"],
        ["tg.sending"] = ["Sending…", "Надсилаю…", "Wysyłam…", "Sende…"],
        ["tg.toolarge"] = ["The file is too large for Telegram.", "Файл завеликий для Telegram.", "Plik jest za duży dla Telegrama.", "Die Datei ist zu groß für Telegram."],
        ["tg.error"] = ["Sorry, something went wrong.", "Вибачте, сталася помилка.", "Przepraszamy, wystąpił błąd.", "Entschuldigung, etwas ist schiefgelaufen."],
        ["tg.uploadHelp"] = [
            "Send a book file to upload it to the library.",
            "Надішліть файл книги, щоб завантажити його до бібліотеки.",
            "Wyślij plik książki, aby dodać go do biblioteki.",
            "Schick mir eine Buchdatei, um sie in die Bibliothek hochzuladen."],
        ["tg.uploadNeedsAccount"] = [
            "Uploading needs a library account. Link Telegram from the settings page of the library website first.",
            "Для завантаження потрібен обліковий запис бібліотеки. Спочатку прив'яжіть Telegram на сторінці налаштувань сайту бібліотеки.",
            "Przesyłanie wymaga konta w bibliotece. Najpierw połącz Telegram na stronie ustawień biblioteki.",
            "Zum Hochladen ist ein Bibliothekskonto nötig. Verknüpfe Telegram zuerst in den Einstellungen der Bibliothekswebsite."],
        ["tg.uploadOff"] = [
            "Uploading is switched off in this library.",
            "Завантаження книг у цій бібліотеці вимкнено.",
            "Przesyłanie książek jest w tej bibliotece wyłączone.",
            "Das Hochladen ist in dieser Bibliothek ausgeschaltet."],
        ["tg.uploadUnsupported"] = [
            "“{0}” is not a supported book file. Accepted: {1}.",
            "«{0}» — непідтримуваний тип файлу. Підтримуються: {1}.",
            "„{0}” nie jest obsługiwanym plikiem książki. Akceptowane: {1}.",
            "„{0}“ ist kein unterstütztes Buchformat. Erlaubt: {1}."],
        ["tg.uploadEmpty"] = ["“{0}” is empty.", "Файл «{0}» порожній.", "Plik „{0}” jest pusty.", "„{0}“ ist leer."],
        ["tg.uploadTooLarge"] = [
            "“{0}” is too large: the limit is {1} MB.",
            "Файл «{0}» завеликий: обмеження — {1} МБ.",
            "Plik „{0}” jest za duży: limit to {1} MB.",
            "„{0}“ ist zu groß: Das Limit liegt bei {1} MB."],
        ["tg.uploadBusy"] = [
            "Too many uploads in a short time. Please wait a few minutes and try again.",
            "Забагато завантажень за короткий час. Зачекайте кілька хвилин і спробуйте знову.",
            "Zbyt wiele przesłań w krótkim czasie. Odczekaj kilka minut i spróbuj ponownie.",
            "Zu viele Uploads in kurzer Zeit. Bitte warte ein paar Minuten und versuche es erneut."],
        ["tg.uploadedPublic"] = [
            "“{0}” is uploaded and will appear in the library after a short scan. It is public: everyone who can open the library sees it.",
            "«{0}» завантажено, книга з'явиться в бібліотеці після короткого сканування. Вона публічна: її бачать усі, хто має доступ до бібліотеки.",
            "„{0}” przesłano; pojawi się w bibliotece po krótkim skanowaniu. Jest publiczna: widzą ją wszyscy z dostępem do biblioteki.",
            "„{0}“ ist hochgeladen und erscheint nach einem kurzen Scan in der Bibliothek. Es ist öffentlich: Alle mit Zugang zur Bibliothek sehen es."],
        ["tg.uploadedPrivate"] = [
            "“{0}” is uploaded and will appear in the library after a short scan. It is private: only you and the admins see it.",
            "«{0}» завантажено, книга з'явиться в бібліотеці після короткого сканування. Вона приватна: її бачите лише ви та адміністратори.",
            "„{0}” przesłano; pojawi się w bibliotece po krótkim skanowaniu. Jest prywatna: widzisz ją tylko ty i administratorzy.",
            "„{0}“ ist hochgeladen und erscheint nach einem kurzen Scan in der Bibliothek. Es ist privat: Nur du und die Admins sehen es."],
        ["tg.makePrivate"] = ["🔒 Make private", "🔒 Зробити приватною", "🔒 Ustaw jako prywatną", "🔒 Privat machen"],
        ["tg.makePublic"] = ["🌐 Make public", "🌐 Зробити публічною", "🌐 Ustaw jako publiczną", "🌐 Öffentlich machen"],
        ["tg.send"] = ["📤 Send to e-reader", "📤 Надіслати на рідер", "📤 Wyślij na czytnik", "📤 An den E-Reader senden"],
        ["tg.sendQueued"] = [
            "Sending “{0}” to {1}…",
            "Надсилаю «{0}» на {1}…",
            "Wysyłam „{0}” na {1}…",
            "Sende „{0}“ an {1}…"],
        ["tg.sent"] = [
            "“{0}” is sent to {1}. It can take a few minutes to arrive.",
            "«{0}» надіслано на {1}. Доставка може тривати кілька хвилин.",
            "„{0}” wysłano na {1}. Dostarczenie może potrwać kilka minut.",
            "„{0}“ ist an {1} gesendet. Bis es ankommt, kann es einige Minuten dauern."],
        ["tg.sendNoAddress"] = [
            "First add your e-reader's mail address on the settings page of the library website.",
            "Спочатку додайте поштову адресу рідера на сторінці налаштувань сайту бібліотеки.",
            "Najpierw dodaj adres e-mail czytnika na stronie ustawień biblioteki.",
            "Trage zuerst die Mailadresse deines E-Readers in den Einstellungen der Bibliothekswebsite ein."],
        ["tg.sendTooLarge"] = [
            "“{0}” is too large to send: {1} MB, the limit is {2} MB.",
            "«{0}» завелика для надсилання: {1} МБ, обмеження — {2} МБ.",
            "„{0}” jest za duża, by ją wysłać: {1} MB, limit to {2} MB.",
            "„{0}“ ist zu groß zum Senden: {1} MB, erlaubt sind {2} MB."],
        ["tg.sendTooMany"] = [
            "You have sent many books in a short time. Please try again later.",
            "Ви надіслали багато книг за короткий час. Спробуйте пізніше.",
            "Wysłano wiele książek w krótkim czasie. Spróbuj później.",
            "Du hast in kurzer Zeit viele Bücher gesendet. Bitte versuche es später erneut."],
        ["tg.sendFailed"] = [
            "“{0}” was not sent: the mail server did not accept it. Please try again later.",
            "«{0}» не надіслано: поштовий сервер не прийняв листа. Спробуйте пізніше.",
            "„{0}” nie wysłano: serwer poczty nie przyjął wiadomości. Spróbuj później.",
            "„{0}“ wurde nicht gesendet: Der Mailserver hat die Mail nicht angenommen. Bitte versuche es später erneut."],
        ["tg.sendUnavailable"] = [
            "This book can't be sent.",
            "Цю книгу не можна надіслати.",
            "Tej książki nie można wysłać.",
            "Dieses Buch kann nicht gesendet werden."],
        ["mail.book"] = ["{0}\n\nSent from {1}.", "{0}\n\nНадіслано з бібліотеки «{1}».", "{0}\n\nWysłano z biblioteki „{1}”.", "{0}\n\nGesendet von {1}."],
        ["mail.test.subject"] = ["Test mail from {0}", "Тестовий лист від {0}", "Wiadomość testowa od {0}", "Testmail von {0}"],
        ["mail.test"] = [
            "The mail settings of {0} work.",
            "Поштові налаштування «{0}» працюють.",
            "Ustawienia poczty „{0}” działają.",
            "Die Maileinstellungen von {0} funktionieren."],
    }.ToFrozenDictionary();

    public static string Get(string lang, string key)
    {
        if (!Table.TryGetValue(key, out var values))
        {
            return key;
        }

        return (UiLanguages.Match(lang) ?? UiLanguages.Default) switch
        {
            "uk" => values[1],
            "pl" => values[2],
            "de" => values[3],
            _ => values[0],
        };
    }

    public static string Format(string lang, string key, params object?[] args) =>
        string.Format(System.Globalization.CultureInfo.InvariantCulture, Get(lang, key), args);
}
