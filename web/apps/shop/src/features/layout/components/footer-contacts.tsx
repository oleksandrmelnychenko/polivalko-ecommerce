import { connection } from "next/server";
import Link from "@/shared/ui/idle-link";
import { getContacts, getSeller, activeSocialLinks, SpecialDays, SocialLinksList } from "@/features/content/server";
import { safeHttpUrl } from "@polivalko/shared/lib/safe-url";
import { ClockIcon, PhoneIcon, PinIcon } from "@polivalko/shared/ui/icons";
import { contactPhones } from "../lib/contact-phones";

export async function FooterContacts() {
  await connection();
  const contacts = await getContacts().catch(() => null);
  const socials = activeSocialLinks(contacts);
  const addressLabel = contacts?.address?.trim() || "Як нас знайти";
  const safeMapUrl = safeHttpUrl(contacts?.mapUrl);
  return (
    <>
      <ul className="footer__contacts">
        {contacts?.email && <li className="footer__email"><a href={"mailto:" + contacts.email}>{contacts.email}</a></li>}
        {contactPhones(contacts).map(({ label, number, dial }) => (
          <li className="footer__phone" key={dial}><PhoneIcon /><a href={`tel:${dial}`} aria-label={`${label}: ${number}`}>{number}</a></li>
        ))}
        {contacts?.schedule && (
          <li>
            <ClockIcon />
            <div>
              <span>{contacts.schedule}</span>
              <SpecialDays days={contacts.specialDays} limit={3} />
            </div>
          </li>
        )}
        {socials.length > 0 && <li className="footer__social-row"><SocialLinksList links={socials} /></li>}
        <li>
          <PinIcon />
          {safeMapUrl
            ? <a href={safeMapUrl} target="_blank" rel="noopener noreferrer">{addressLabel}</a>
            : <Link href="/contacts">{addressLabel}</Link>}
        </li>
      </ul>
    </>
  );
}

export async function FooterSeller() {
  await connection();
  const seller = await getSeller().catch(() => null);
  const name = seller?.name?.trim();
  if (!name) return null;
  const tax = seller?.taxId?.trim();
  return <> · {name}{tax ? ` (РНОКПП ${tax})` : ""}</>;
}
