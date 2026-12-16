import { getContacts } from "@/features/content/server";
import { contactPhones } from "../lib/contact-phones";
import { getServiceLinks } from "../lib/service-links";
import { connection } from "next/server";
import { getCategoryTree, summarizeProducts } from "@/features/catalog/server";
import { mobilePageLinks, pageLinks, saleLink } from "../lib/nav-links";
import { MainNav } from "./main-nav";
import { toMenuCategory } from "../lib/menu-category";
import { NavFallback } from "./nav-fallback";

export async function HeaderNav() {
  await connection();
  const [categories, sale, services, contacts] = await Promise.all([
    getCategoryTree().catch(() => null),
    summarizeProducts({ onSale: true, includeFacets: false }).catch(() => null),
    getServiceLinks(),
    getContacts().catch(() => null),
  ]);
  if (!categories) return <NavFallback />;
  const hasSale = Boolean(sale && sale.totalItems > 0);
  const links = hasSale ? [saleLink, ...pageLinks] : pageLinks;
  const mobilePages = hasSale ? [saleLink, ...mobilePageLinks] : mobilePageLinks;

  return <MainNav phones={contactPhones(contacts)} categories={categories.map(toMenuCategory)} links={links} mobilePages={mobilePages} services={services} />;
}
