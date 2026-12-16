"use client";

import { PhoneLink } from "./phone-link";
import dynamic from "next/dynamic";
import Link from "@/shared/ui/idle-link";
import { useRef, useState, type MouseEvent, type ReactNode, type ToggleEvent } from "react";
import { usePathname } from "next/navigation";
import { CategoryPicture, containsCategory } from "./mega-column";
import type { contactPhones } from "../lib/contact-phones";
import type { MenuCategory } from "../lib/menu-category";
import { ArrowRightIcon, ChevronDownIcon, CloseIcon } from "@polivalko/shared/ui/icons";

import { GardenServicesIcon } from "@polivalko/shared/ui/service-icon";
import type { NavLink, ServiceNavLink } from "../lib/nav-links";

const CategoryLinks = dynamic(() => import("./category-links").then((m) => m.CategoryLinks), { ssr: false });
const ServiceMenuLinks = dynamic(() => import("./service-menu-links").then((m) => m.ServiceMenuLinks), { ssr: false });

function MenuSection({ className, current, heading, children }: {
  className: string;
  current: boolean;
  heading: ReactNode;
  children: ReactNode;
}) {
  const [expanded, setExpanded] = useState(current);
  return (
    <details
      className={className}
      name="mobile-catalog-section"
      open={current}
      onToggle={(event) => setExpanded(event.currentTarget.open)}
    >
      <summary>{heading}<ChevronDownIcon /></summary>
      {expanded && children}
    </details>
  );
}

export function MobileMenu({ phones, categories, pages, services }: { phones: ReturnType<typeof contactPhones>; categories: MenuCategory[]; pages: NavLink[]; services: ServiceNavLink[] }) {
  const menu = useRef<HTMLDivElement>(null);
  const [opened, setOpened] = useState(false);
  const pathname = usePathname();

  function closeOnNavigate(event: MouseEvent<HTMLDivElement>) {
    if ((event.target as HTMLElement).closest("a")) menu.current?.hidePopover();
  }

  function handleToggle(event: ToggleEvent<HTMLDivElement>) {
    setOpened(event.newState === "open");
  }

  return (
    <div id="mobile-menu" ref={menu} popover="auto" role="dialog" aria-modal="true" aria-label="Меню й каталог" className="mega" data-nosnippet="" onClick={closeOnNavigate} onToggle={handleToggle}>
      {opened && <>
        <div className="mega__head">
          <p className="mega__title">Каталог</p>
          <Link href="/catalog" className="mega__all">Увесь каталог <ArrowRightIcon /></Link>
          <button type="button" className="icon-btn" popoverTarget="mobile-menu" popoverTargetAction="hide" aria-label="Закрити меню">
            <CloseIcon />
          </button>
        </div>
        {services.length > 0 && (
          <MenuSection
            className="mobile-services"
            current={pathname.startsWith("/services")}
            heading={<><GardenServicesIcon aria-hidden="true" stroke={1.75} />Послуги для саду</>}
          >
            <Link href="/services" className="mobile-services__all">Усі послуги <ArrowRightIcon /></Link>
            <ServiceMenuLinks services={services} pathname={pathname} />
          </MenuSection>
        )}
        <nav aria-label="Розділи каталогу">
          <ul className="mega__grid">
            {categories.map((c) => {
              const head = (
                <>
                  <CategoryPicture category={c} />
                  <span>{c.name}</span>
                </>
              );
              return (
                <li key={c.id}>
                  {c.children.length > 0 ? (
                    <MenuSection className="mega__group" current={containsCategory(c, pathname)} heading={head}>
                      <div className="mega__subs">
                        <Link href={`/catalog/${c.slug}`} aria-current={pathname === `/catalog/${c.slug}` ? "page" : undefined}>Усі товари розділу <ArrowRightIcon /></Link>
                        <CategoryLinks categories={c.children} pathname={pathname} />
                      </div>
                    </MenuSection>
                  ) : (
                    <Link href={`/catalog/${c.slug}`} aria-current={pathname === `/catalog/${c.slug}` ? "page" : undefined}>{head}</Link>
                  )}
                </li>
              );
            })}
          </ul>
        </nav>
        <div className="mega__foot">
          {phones.map(phone => <PhoneLink key={phone.dial} phone={phone} />)}
          <nav aria-label="Покупцям" className="mega__pages">
            {pages.filter(p => !services.length || p.href !== "/services").map((p) => (
              <Link key={p.href} href={p.href}>
                {p.label}
              </Link>
            ))}
          </nav>
        </div>
      </>}
    </div>
  );
}
