import type { contactPhones } from "../lib/contact-phones";

export function PhoneLink({ phone }: { phone: ReturnType<typeof contactPhones>[number] }) {
  return (
    <a className="contact-phone" href={`tel:${phone.dial}`}>
      <span>{phone.label}</span>
      <strong>{phone.number}</strong>
    </a>
  );
}
