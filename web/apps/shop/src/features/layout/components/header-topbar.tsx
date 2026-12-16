import { PhoneLink } from "./phone-link";
import { connection } from "next/server";
import Link from "@/shared/ui/idle-link";
import { activeSocialLinks, getContacts, SocialLinksList } from "@/features/content/server";
import { PinIcon } from "@polivalko/shared/ui/icons";
import { contactPhones } from "../lib/contact-phones";

export async function HeaderTopbar() {
  await connection();
  const contacts = await getContacts().catch(() => null);
  const socials = activeSocialLinks(contacts);
  const city = contacts?.address?.split(",")[0]?.trim();
  const phones = contactPhones(contacts);
  if (!city && phones.length === 0 && socials.length === 0) return null;
  return (
    <div className="site-header__top" data-nosnippet="">
      <div className="container site-header__top-inner">
        {city ? (
          <Link href="/contacts" prefetch={false} className="site-header__city">
            <PinIcon />
            {city}
          </Link>
        ) : (
          <span />
        )}
        <div className="site-header__reach">
          {socials.length > 0 && (
            <SocialLinksList links={socials} iconsOnly />
          )}
          {phones.map(phone => <PhoneLink key={phone.dial} phone={phone} />)}
          {contacts?.schedule && <small className="site-header__schedule">{contacts.schedule}</small>}
        </div>
      </div>
    </div>
  );
}
