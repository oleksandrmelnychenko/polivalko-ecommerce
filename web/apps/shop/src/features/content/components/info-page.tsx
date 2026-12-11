import "../styles/offer.css";
import Link from "next/link";
import { notFound } from "next/navigation";
import { connection } from "next/server";
import { Suspense, type ReactNode } from "react";
import { AlertIcon, PhoneIcon } from "@polivalko/shared/ui/icons";
import { getContacts, getPage, getSeller } from "../api/server";
import { htmlSections } from "../lib/html-sections";
import { PageHead } from "./page-head";

const TOC_MIN_SECTIONS = 7;

type InfoPageProps = { slug: string; title: string; children?: ReactNode; layout?: "document" | "privacy" | "returns" | "offer" };

function DocumentHeaderAction({ layout }: Pick<InfoPageProps, "layout">) {
  if (layout === "returns") return <Link href="/contacts" className="btn btn--graphite"><PhoneIcon /> Зв’язатися з магазином</Link>;
  return null;
}

export function InfoPage({ slug, title, children, layout = "document" }: InfoPageProps) {
  return (
    <div className={`container doc-page doc-page--${layout}`}>
      <Suspense fallback={<div className="doc__loading" role="status">Завантажуємо текст сторінки…</div>}>
        <InfoContent slug={slug} title={title} layout={layout}>{children}</InfoContent>
      </Suspense>
    </div>
  );
}

async function InfoContent({ slug, title, children, layout }: InfoPageProps) {
  await connection();
  const isReturns = layout === "returns";
  const [page, contacts, seller] = await Promise.all([
    getPage(slug),
    isReturns ? getContacts().catch(() => null) : Promise.resolve(null),
    isReturns ? getSeller().catch(() => null) : Promise.resolve(null),
  ]);
  if (!page) notFound();
  const phone = page.bodyHtml
    ? null
    : (contacts ?? (await getContacts().catch(() => null)))?.storePhone?.trim() || null;
  const returnAddress =
    contacts?.address?.trim() ||
    seller?.address?.trim() ||
    "м. Буча, вул. Депутатська, 1-В, ТК «Варшавський», павільйон 8–12, Київська обл., 08292";
  const returnContact = [contacts?.storePhone?.trim() || seller?.phone?.trim(), contacts?.email?.trim() || seller?.email?.trim()]
    .filter(Boolean)
    .join(" · ");
  const { intro, sections } = page.bodyHtml ? htmlSections(page.bodyHtml) : { intro: "", sections: [] };
  const anchor = (index: number) => `part-${index + 1}`;
  const leafSeparated = layout === "offer" || layout === "privacy" || layout === "returns";
  const toc = !leafSeparated && sections.length >= TOC_MIN_SECTIONS;

  return (
    <PageHead path={`/${slug}`} title={page.title || title} lead={page.lead} actions={<DocumentHeaderAction layout={layout} />}>
    <div className={toc ? "doc" : "doc doc--single"}>
        {toc && (
          <nav className="doc__toc" aria-label="Зміст сторінки">
            <p className="doc__toc-title">Зміст</p>
            <ul>
              {sections.map((section, index) => (
                <li key={anchor(index)}>
                  <a href={`#${anchor(index)}`}>{section.title}</a>
                </li>
              ))}
            </ul>
          </nav>
        )}

        <div className={leafSeparated ? "doc__body leaf-separated" : "doc__body"}>
          {intro && (
            <div className="doc__note">
              {layout === "document" && <AlertIcon />}
              <div className="prose" dangerouslySetInnerHTML={{ __html: intro }} />
            </div>
          )}
          {sections.map((section, index) => (
            <section key={anchor(index)} id={anchor(index)} className={layout === "returns" && index === 0 ? "doc__section customer-return-window" : "doc__section"} aria-labelledby={`${anchor(index)}-title`}>
              <h2 id={`${anchor(index)}-title`}>{layout === "offer" ? section.title.replace(/^\d+[.)]\s+/u, "") : section.title}</h2>
              <div className="prose" dangerouslySetInnerHTML={{ __html: section.html }} />
            </section>
          ))}
          {!page.bodyHtml && (
            <div className="empty">
              <h2>Текст ще не додано</h2>
              {phone ? (
                <p>Поки що умови можна уточнити телефоном у магазині: {phone}.</p>
              ) : (
                <p>
                  Поки що умови можна уточнити в магазині: контакти є на сторінці{" "}
                  <Link href="/contacts" className="link">
                    «Контакти»
                  </Link>
                  .
                </p>
              )}
            </div>
          )}
          {isReturns && (
            <section className="doc__section doc__seller" aria-labelledby="returns-summary-title">
              <h2 id="returns-summary-title">Основні умови повернення та обміну</h2>
              <dl className="doc__facts">
                <div>
                  <dt>Термін повернення та обміну</dt>
                  <dd>14 календарних днів із дня отримання замовлення</dd>
                </div>
                <div>
                  <dt>Які товари можна повернути</dt>
                  <dd>Нові товари належної якості (без слідів використання, у повній комплектації) та товари з виробничим браком або помилкою комплектації; доступний обмін</dd>
                </div>
                <div>
                  <dt>Способи повернення</dt>
                  <dd>У магазині в Бучі, у відділенні чи поштоматі або поштовим відправленням Новою поштою</dd>
                </div>
                <div>
                  <dt>Адреса для повернення</dt>
                  <dd>{returnAddress}</dd>
                </div>
                <div>
                  <dt>Вартість доставки повернення</dt>
                  <dd>Для товару належної якості — за рахунок покупця (за тарифами Нової пошти) або безкоштовно в магазині; у разі браку чи помилки комплектації — за рахунок продавця</dd>
                </div>
                <div>
                  <dt>Комісія за повернення</dt>
                  <dd>Безкоштовно (0 грн)</dd>
                </div>
                <div>
                  <dt>Термін повернення коштів</dt>
                  <dd>До 2 робочих днів після отримання та перевірки товару (на ту саму картку або за узгодженими реквізитами)</dd>
                </div>
                {returnContact && (
                  <div>
                    <dt>Контакти для звернення</dt>
                    <dd translate="no">{returnContact}</dd>
                  </div>
                )}
              </dl>
            </section>
          )}
          {children}
          {layout === "privacy" && page.bodyHtml && (
            <Link href="/contacts" className="privacy-contact">Звернутися щодо даних <span aria-hidden="true">→</span></Link>
          )}
        </div>
      </div>
    </PageHead>
  );
}
