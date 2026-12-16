export function contactPhones(contacts?: { storePhone?: string | null; servicesPhone?: string | null; buchaPhone?: string | null } | null) {
  return [
    { label: "Оформлення продажів", number: contacts?.storePhone?.trim() },
    { label: "Надання послуг", number: contacts?.servicesPhone?.trim() },
    { label: "Магазин у Бучі", number: contacts?.buchaPhone?.trim() },
  ].map((phone) => ({ ...phone, dial: phone.number?.replace(/[^\d+]/g, "") }))
    .filter((phone, index, all) => phone.dial && all.findIndex((other) => other.dial === phone.dial) === index);
}
