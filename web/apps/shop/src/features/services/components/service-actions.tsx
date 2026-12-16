import Link from "next/link";
import { ArrowRightIcon, PhoneIcon } from "@polivalko/shared/ui/icons";
import { getContacts } from "@/shared/lib/site-contacts";
import "../styles/service-actions.css";

export async function ServiceActions({ href }: { href: string }) {
  const contacts = await getContacts().catch(() => null);
  const number = contacts?.servicesPhone?.trim() || "+380738685222";
  const dial = number.replace(/[^\d+]/g, "");
  return (
    <div className="service-actions">
      <Link href={href} className="btn btn--graphite">Залишити заявку <ArrowRightIcon /></Link>
      <a className="btn service-actions__call" href={"tel:" + dial}>
        <PhoneIcon />
        <span>Подзвонити<strong translate="no">{dial === "+380738685222" ? "073 868 52 22" : number}</strong></span>
      </a>
    </div>
  );
}
