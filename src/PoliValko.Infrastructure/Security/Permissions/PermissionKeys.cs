namespace PoliValko.Infrastructure.Security.Permissions;

public static class PermissionKeys
{
    public const string DashboardView = "dashboard.page.view";
    public const string AccountingView = "accounting.registers.view";
    public const string AccountingEdit = "accounting.registers.edit";
    public const string AccountingPost = "accounting.invoices.post";
    public const string AccountingPay = "accounting.payments.record";
    public const string PosSales = "pos.sales.record";
    public const string AccountingOpening = "accounting.stock.open";
    public const string AccountingBalanceOpening = "accounting.settlements.open";
    public const string SupplierPurchasing = "accounting.suppliers.purchasing";
    public const string Trade = "accounting.trade.manage";
    public const string SupplierMovement = "accounting.suppliers.movement";
    public const string FinanceExpensesCreate = "finance.expenses.create";
    public const string ProductPricesAdjust = "catalog.prices.adjust";
    public const string ProductHistoryView = "catalog.products.history";
    public const string FinanceAccountsView = "finance.accounts.view";
    public const string FinanceExpensesView = "finance.expenses.view";
    public const string FinanceExpensesManage = "finance.expenses.manage";
    public const string AccountingOrganizationsManage = "accounting.organizations.manage";

    public const string ProductAnalyticsView = "analytics.products.view";

    public const string OrdersView = "orders.page.view";

    public const string OrdersStatusChange = "orders.status.change";

    public const string OrdersRefundCreate = "orders.refund.create";

    public const string OrdersExport = "orders.export";
    public const string DnTradeArchiveView = "dntrade.archive.view";
    public const string DnTradeArchiveImport = "dntrade.archive.import";
    public const string DnTradeArchiveOriginal = "dntrade.archive.original";

    public const string CustomersView = "customers.page.view";

    public const string CustomerAccountsManage = "customers.accounts.manage";

    public const string RequestsView = "requests.page.view";

    public const string RequestsStatusChange = "requests.status.change";

    public const string ProductsView = "catalog.products.view";

    public const string ProductsDelete = "catalog.products.delete";
    public const string ProductsEdit = "catalog.products.edit";

    public const string CollectionsManage = "catalog.collections.manage";

    public const string CategoriesManage = "catalog.categories.manage";

    public const string AttributesManage = "catalog.attributes.manage";

    public const string BrandsManage = "catalog.brands.manage";

    public const string LabelsManage = "catalog.labels.manage";

    public const string RedirectsManage = "catalog.redirects.manage";

    public const string CatalogImportRun = "catalog.import.run";

    public const string SiteContentManage = "content.site.manage";

    public const string SiteHomeManage = "site.home.manage";

    public const string SiteSeoManage = "site.seo.manage";

    public const string PickupManage = "delivery.pickup.manage";

    public const string SettingsShopManage = "settings.shop.manage";

    public const string SettingsNavkoloManage = "settings.navkolo.manage";

    public const string SettingsNotificationsManage = "settings.notifications.manage";

    public const string SettingsPaymentsManage = "settings.payments.manage";

    public const string FiscalRegistersSwitch = "fiscal.registers.switch";

    public const string IntegrationStatusView = "integration.status.view";

    public const string IntegrationJobsRun = "integration.jobs.run";

    public const string IntegrationOutboxManage = "integration.outbox.manage";

    public const string AuditView = "audit.page.view";

    public const string StaffUsersManage = "staff.users.manage";

    public const string StaffRolesManage = "staff.roles.manage";
}
