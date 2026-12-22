namespace PoliValko.Infrastructure.Security.Permissions;

public static class PermissionCatalog
{
    public const string Version = "2026-12-22.1";

    public static readonly IReadOnlyList<PermissionDefinition> Permissions =
    [
        new(PermissionKeys.AccountingView, "Облік: перегляд реєстрів", "Контрагенти, накладні, залишки складу, списання, взаєморозрахунки й перегляд реквізитів організацій (ФОП) для друку.", "accounting", "Облік", PermissionRisk.High),
        new(PermissionKeys.AccountingEdit, "Облік: створення записів", "Створення контрагентів, чернеток накладних, списань, кас і довідників організацій (ФОП) та складів.", "accounting", "Облік", PermissionRisk.High),
        new(PermissionKeys.AccountingPost, "Проведення накладних", "Оприбуткування, списання та відвантаження зі складу, визнання боргу за накладною і сторнування операцій у касах.", "accounting", "Облік", PermissionRisk.High),
        new(PermissionKeys.AccountingPay, "Реєстрація оплат", "Зарахування отриманих і сплачених коштів за проведеними накладними, перекази між касами та витрати з кас.", "accounting", "Облік", PermissionRisk.High),
        new(PermissionKeys.PosSales, "Продажі через касу", "Роздрібні продажі, повернення за чеком і робота зі зміною без службових внесень, вилучень і переказів.", "accounting", "Облік", PermissionRisk.High),
        new(PermissionKeys.AccountingOpening, "Введення початкових залишків", "Звірена кількість товару за організацією і складом до першого проведення.", "accounting", "Облік", PermissionRisk.High),
        new(PermissionKeys.AccountingBalanceOpening, "Підтвердження початкових боргів", "Вибір звіту переходу й зарахування звіреного боргу контрагенту.", "accounting", "Облік", PermissionRisk.High),
        new(PermissionKeys.SupplierPurchasing, "Рекомендації до закупівлі", "Перегляд потреби в товарах і формування замовлення за постачальниками.", "accounting", "Облік", PermissionRisk.High),
        new(PermissionKeys.Trade, "Товарооблік і рахунки на оплату", "Рахунки на оплату, накладні, повернення, склад і товарні документи без банківських та касових операцій.", "accounting", "Облік", PermissionRisk.High),
        new(PermissionKeys.SupplierMovement, "Рух за постачальником", "Продажі з урахуванням повернень у закупівельних цінах за період.", "accounting", "Облік", PermissionRisk.High),
        new(PermissionKeys.FinanceExpensesCreate, "Внесення витрат", "Додавання операційних витрат за активними статтями поза касами без доступу до фінансового звіту.", "accounting", "Облік", PermissionRisk.High),
        new(PermissionKeys.FinanceAccountsView, "Каси й рахунки: перегляд залишків", "Перегляд залишків у касах, банківських рахунках організацій (ФОП), руху коштів і нерозподілених оплат.", "accounting", "Облік", PermissionRisk.High),
        new(PermissionKeys.FinanceExpensesView, "Витрати: перегляд звіту", "Перегляд звіту про витрати, планів місяця, валового прибутку, статей витрат і списань на власні потреби.", "accounting", "Облік", PermissionRisk.High),
        new(PermissionKeys.FinanceExpensesManage, "Витрати: внесення, статті й плани", "Створення й редагування статей витрат, внесення та видалення витрат поза касами, призначення статей і зміна плану місяця.", "accounting", "Облік", PermissionRisk.High),
        new(PermissionKeys.AccountingOrganizationsManage, "Організації (ФОП): редагування реквізитів", "Редагування реквізитів організацій (ФОП) — ЄДРПОУ / РНОКПП, IBAN, банк, адреса, підписант — для друку документів.", "accounting", "Облік", PermissionRisk.High),
        new(PermissionKeys.DashboardView, "Огляд: перегляд показників", "Оборот, замовлення, статуси й популярні товари за період.", "dashboard", "Огляд", PermissionRisk.Low),
        new(PermissionKeys.ProductAnalyticsView, "Аналітика товарів: перегляд", "Попит, оборот, повернення, прогнози й залишки за товарами з сайту й архіву продажів.", "analytics", "Аналітика", PermissionRisk.Medium),

        new(PermissionKeys.OrdersView, "Замовлення: список і картка", "Список, пошук, картка, оплати, чеки, повернення й історія замовлення.", "orders", "Замовлення", PermissionRisk.Low),
        new(PermissionKeys.OrdersStatusChange, "Зміна статусу замовлення", "Підтвердження, відправлення, видача, скасування, також масово; службова нотатка.", "orders", "Замовлення", PermissionRisk.Medium),
        new(PermissionKeys.OrdersRefundCreate, "Оформлення повернення коштів", "Повне чи часткове повернення за позиціями.", "orders", "Замовлення", PermissionRisk.High),
        new(PermissionKeys.OrdersExport, "Експорт замовлень у CSV", "Вивантаження вибірки з контактами покупців.", "orders", "Замовлення", PermissionRisk.Medium),
        new(PermissionKeys.DnTradeArchiveView, "Архів DNTrade: перегляд", "Перегляд історичних записів DNTrade.", "orders", "Замовлення", PermissionRisk.Medium),
        new(PermissionKeys.DnTradeArchiveImport, "Архів DNTrade: імпорт", "Завантаження історичних записів DNTrade з файлу NDJSON.", "orders", "Замовлення", PermissionRisk.High),
        new(PermissionKeys.DnTradeArchiveOriginal, "Архів DNTrade: завантаження оригіналів", "Завантаження вихідних JSON-записів DNTrade, які можуть містити персональні дані.", "orders", "Замовлення", PermissionRisk.High),

        new(PermissionKeys.CustomersView, "Покупці: список і контакти", "Імена, телефони, пошта, кабінети й історія замовлень покупців.", "customers", "Покупці", PermissionRisk.Medium),
        new(PermissionKeys.CustomerAccountsManage, "Кабінети покупців: блокування, скидання пароля", "Блокування й розблокування кабінету, лист для відновлення пароля.", "customers", "Покупці", PermissionRisk.High),

        new(PermissionKeys.RequestsView, "Заявки на послуги: перегляд", "Заявки з форми послуг на сайті.", "requests", "Заявки", PermissionRisk.Low),
        new(PermissionKeys.RequestsStatusChange, "Зміна статусу заявки", "Взяти в роботу, завершити, скасувати.", "requests", "Заявки", PermissionRisk.Low),

        new(PermissionKeys.ProductPricesAdjust, "Коригування цін", "Ручне коригування роздрібних цін у картці товару й таблиці цін.", "catalog", "Каталог", PermissionRisk.High),
        new(PermissionKeys.ProductHistoryView, "Історія товару", "Перегляд руху товару та змін цін з авторами.", "catalog", "Каталог", PermissionRisk.High),
        new(PermissionKeys.ProductsView, "Товари: перегляд", "Список товарів, залишки й картка товару.", "catalog", "Каталог", PermissionRisk.Low),
        new(PermissionKeys.ProductsDelete, "Товари: остаточне видалення", "Безповоротне видалення товарів без залишків та облікової історії, зокрема масово.", "catalog", "Каталог", PermissionRisk.High),
        new(PermissionKeys.ProductsEdit, "Товари: редагування, фото, видимість", "Назва для вітрини, опис, характеристики, бренд, мітки, SEO, фото, показ на сайті, також масово.", "catalog", "Каталог", PermissionRisk.Medium),
        new(PermissionKeys.CollectionsManage, "Добірки головної", "Склад і порядок добірок на головній сторінці.", "catalog", "Каталог", PermissionRisk.Low),
        new(PermissionKeys.CategoriesManage, "Категорії каталогу", "Створення, зміна й видалення категорій і підкатегорій, фото, опис, фільтри, групи Навколо.", "catalog", "Каталог", PermissionRisk.Medium),
        new(PermissionKeys.AttributesManage, "Характеристики: довідник і фільтри", "Назви, одиниці, вигляд фільтра; перейменування змінює характеристики всіх товарів.", "catalog", "Каталог", PermissionRisk.Medium),
        new(PermissionKeys.BrandsManage, "Бренди", "Довідник брендів: назва, опис, логотип, перейменування й об'єднання.", "catalog", "Каталог", PermissionRisk.Low),
        new(PermissionKeys.LabelsManage, "Мітки товарів", "Мітки «Акція», «Новинка», «Хіт» та власні: колір, порядок, правила показу.", "catalog", "Каталог", PermissionRisk.Low),
        new(PermissionKeys.CatalogImportRun, "Імпорт товарів з файлу", "Завантаження каталогу Навколо з JSON або CSV.", "catalog", "Каталог", PermissionRisk.High),

        new(PermissionKeys.SiteHomeManage, "Головна й банери", "Банери, оголошення, порядок і тексти блоків головної сторінки.", "site", "Сайт", PermissionRisk.Medium),
        new(PermissionKeys.SiteContentManage, "Сторінки й послуги", "Тексти сторінок і напрями послуг.", "site", "Сайт", PermissionRisk.Medium),
        new(PermissionKeys.RedirectsManage, "Перенаправлення адрес (SEO)", "Перенаправлення старих адрес сайту (301).", "site", "Сайт", PermissionRisk.Medium),
        new(PermissionKeys.SiteSeoManage, "SEO: меташаблони", "Шаблони заголовків і описів товарів і категорій.", "site", "Сайт", PermissionRisk.Medium),

        new(PermissionKeys.SettingsShopManage, "Магазин: контакти, графік, реквізити", "Контакти, графік роботи, особливі дні, соцмережі й реквізити продавця.", "settings", "Налаштування", PermissionRisk.High),
        new(PermissionKeys.PickupManage, "Доставка й самовивіз", "Способи доставки, точки самовивозу: адреса, графік, інструкція, видимість.", "settings", "Налаштування", PermissionRisk.Medium),
        new(PermissionKeys.SettingsNavkoloManage, "Навколо: підключення", "Ключ доступу, склад і ввімкнення синхронізації.", "settings", "Налаштування", PermissionRisk.High),
        new(PermissionKeys.SettingsNotificationsManage, "Сповіщення", "Куди й про які події надсилати сповіщення працівникам.", "settings", "Налаштування", PermissionRisk.Medium),
        new(PermissionKeys.SettingsPaymentsManage, "Оплата й каса: банки, Checkbox, ключі", "Які банки приймають оплату на сайті (monobank, ПриватБанк), Apple Pay і Google Pay, налаштування ПРРО Checkbox, коли видається чек, і секретні ключі.", "settings", "Налаштування", PermissionRisk.High),
        new(PermissionKeys.FiscalRegistersSwitch, "ПРРО (Checkbox): перемикання на касі", "Перегляд підключених ПРРО для ФОПів і перемикання активних кас у верхній панелі без доступу до ключів і паролів Checkbox.", "settings", "Налаштування", PermissionRisk.Medium),

        new(PermissionKeys.IntegrationStatusView, "Стан синхронізацій", "Останні запуски, помилки, стан Нової пошти, оплати й чеків.", "integration", "Інтеграції", PermissionRisk.Low),
        new(PermissionKeys.IntegrationJobsRun, "Запуск синхронізацій вручну", "Позаплановий запуск фонових завдань.", "integration", "Інтеграції", PermissionRisk.Medium),
        new(PermissionKeys.IntegrationOutboxManage, "Черга операцій і повтор", "Операції, які не вдалися після всіх автоматичних спроб, і ручний повтор.", "integration", "Інтеграції", PermissionRisk.High),

        new(PermissionKeys.AuditView, "Журнал змін", "Хто, коли й що змінив у консолі.", "system", "Система", PermissionRisk.Medium),
        new(PermissionKeys.StaffUsersManage, "Працівники: створення, ролі, паролі, блокування", "Облікові записи працівників і призначення ролей.", "system", "Система", PermissionRisk.High),
        new(PermissionKeys.StaffRolesManage, "Ролі та права", "Створення ролей і налаштування їхніх прав.", "system", "Система", PermissionRisk.High),
    ];

    public static readonly IReadOnlyList<string> ManagerDefaults =
    [
        PermissionKeys.OrdersView,
        PermissionKeys.OrdersStatusChange,
        PermissionKeys.CustomersView,
        PermissionKeys.RequestsView,
        PermissionKeys.RequestsStatusChange,
        PermissionKeys.ProductsView,
        PermissionKeys.ProductsEdit,
        PermissionKeys.CollectionsManage,
        PermissionKeys.LabelsManage,
        PermissionKeys.AccountingView,
        PermissionKeys.AccountingEdit,
        PermissionKeys.AccountingPost,
        PermissionKeys.PosSales,
        PermissionKeys.SupplierPurchasing,
        PermissionKeys.Trade,
        PermissionKeys.SupplierMovement,
        PermissionKeys.FinanceExpensesCreate,
        PermissionKeys.ProductPricesAdjust,
        PermissionKeys.ProductHistoryView,
        PermissionKeys.FiscalRegistersSwitch,
    ];

    public static readonly IReadOnlyList<string> CashierDefaults =
    [
        PermissionKeys.OrdersView,
        PermissionKeys.OrdersStatusChange,
        PermissionKeys.RequestsView,
        PermissionKeys.RequestsStatusChange,
        PermissionKeys.CustomersView,
        PermissionKeys.ProductsView,
        PermissionKeys.AccountingView,
        PermissionKeys.AccountingEdit,
        PermissionKeys.AccountingPost,
        PermissionKeys.AccountingPay,
        PermissionKeys.FiscalRegistersSwitch,
    ];

    public static readonly IReadOnlyList<string> WarehouseDefaults =
    [
        PermissionKeys.ProductsView,
        PermissionKeys.ProductsEdit,
        PermissionKeys.BrandsManage,
        PermissionKeys.LabelsManage,
        PermissionKeys.AccountingView,
        PermissionKeys.AccountingEdit,
        PermissionKeys.AccountingPost,
    ];

    private static readonly HashSet<string> Keys = Permissions.Select(p => p.Key).ToHashSet(StringComparer.Ordinal);

    public static IReadOnlyList<string> AllKeys { get; } = Permissions.Select(p => p.Key).ToList();

    // These permissions cannot be delegated, including by copying the administrator role.
    public static bool IsAdminOnly(string key) => key is
        PermissionKeys.DashboardView or
        PermissionKeys.ProductAnalyticsView or
        PermissionKeys.FinanceAccountsView or
        PermissionKeys.FinanceExpensesView or
        PermissionKeys.FinanceExpensesManage or
        PermissionKeys.AccountingOpening or
        PermissionKeys.AccountingBalanceOpening or
        PermissionKeys.AccountingOrganizationsManage or
        PermissionKeys.OrdersExport or
        PermissionKeys.DnTradeArchiveView or
        PermissionKeys.DnTradeArchiveImport or
        PermissionKeys.DnTradeArchiveOriginal or
        PermissionKeys.AuditView or
        PermissionKeys.SettingsPaymentsManage or
        PermissionKeys.IntegrationStatusView or
        PermissionKeys.IntegrationOutboxManage;

    public static IReadOnlyList<string> AssignableKeys { get; } = AllKeys.Where(key => !IsAdminOnly(key)).ToArray();

    public static bool Contains(string key) => Keys.Contains(key);

    public static IReadOnlyList<string> Order(IEnumerable<string> keys)
    {
        var set = keys.ToHashSet(StringComparer.Ordinal);
        return Permissions.Where(p => set.Contains(p.Key)).Select(p => p.Key).ToList();
    }
}
