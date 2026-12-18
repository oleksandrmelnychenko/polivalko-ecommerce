export type ContactName = { lastName: string; firstName: string; middleName: string };

export function cleanPart(value: string) {
  return value.trim().replace(/ +/g, " ");
}

// The existing order has one printable name column. Commas retain the boundaries
// of compound names, including when the optional patronymic is absent.
export function orderName(parts: ContactName) {
  const name = [cleanPart(parts.lastName), cleanPart(parts.firstName)];
  if (parts.middleName.trim()) name.push(cleanPart(parts.middleName));
  return name.join(", ");
}

export function displayOrderName(value: string) {
  const parts = value.split(", ");
  return (parts.length === 2 || parts.length === 3) && parts.every(validNamePart) ? parts.join(" ") : value;
}

export function contactParts(value: string): ContactName {
  const parts = value.split(",").map(cleanPart);
  if (parts.length === 2 || parts.length === 3) {
    return { lastName: parts[0], firstName: parts[1], middleName: parts[2] ?? "" };
  }
  // Account profiles and older orders used “Ім’я та прізвище”.
  const [firstName, ...rest] = value.trim().split(/\s+/);
  return { lastName: rest.join(" "), firstName, middleName: "" };
}

export function validNamePart(value: string) {
  const part = cleanPart(value);
  return part.length <= 50 && (part.match(/\p{L}/gu)?.length ?? 0) >= 2 &&
    /^\p{L}[\p{L}\p{M}]*(?:[ '’ʼ‘\x60‐‑-]\p{L}[\p{L}\p{M}]*)*$/u.test(part);
}

export function contactErrors(parts: ContactName, phone: string) {
  const errors: Partial<Record<keyof ContactName | "phone", string>> = {};
  if (!validNamePart(parts.lastName)) errors.lastName = "Вкажіть прізвище, як у документі.";
  if (!validNamePart(parts.firstName)) errors.firstName = "Вкажіть повне ім’я, як у документі.";
  if (parts.middleName.trim() && !validNamePart(parts.middleName)) errors.middleName = "Перевірте по батькові або залиште поле порожнім.";
  if (orderName(parts).length > 100) errors.lastName = "Прізвище, ім’я та по батькові разом мають вміститися у 100 символів.";
  if (!/^\+?[\d ()-]+$/.test(phone.trim()) || !/^(?:380|0)?[1-9]\d{8}$/.test(phone.replace(/\D/g, ""))) {
    errors.phone = "Вкажіть український номер, наприклад +380 67 123 45 67.";
  }
  return errors;
}
