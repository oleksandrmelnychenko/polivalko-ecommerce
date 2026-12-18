import { useState } from "react";
import { UserIcon } from "@polivalko/shared/ui/icons";
import type { FieldProps } from "../lib/field-props";
import { CheckoutStep } from "./checkout-step";

function ContactFields({ recipient = false, field, fieldError }: FieldProps & { recipient?: boolean }) {
  const scope = recipient ? "recipient" : "customer";
  const section = recipient ? "section-recipient shipping " : "section-customer ";
  const phone = recipient ? "recipientPhone" : "phone";
  return (
    <div className="fields-2">
      {[
        { key: "lastName", label: "Прізвище", completion: "family-name", required: true },
        { key: "firstName", label: "Ім’я", completion: "given-name", required: true },
        { key: "middleName", label: "По батькові", completion: "additional-name", required: false },
      ].map(({ key, label, completion, required }) => {
        const id = scope + "." + key;
        return (
          <div key={key} className="field">
            <label htmlFor={id}>{label}{!required && <span className="field__optional">(за наявності)</span>}</label>
            <input id={id} name={id} autoComplete={section + completion} autoCapitalize="words" spellCheck={false}
              required={required} maxLength={50} {...field(id)} />
            {fieldError(id)}
          </div>
        );
      })}
      <div className="field">
        <label htmlFor={phone}>{recipient ? "Телефон отримувача" : "Номер телефону"}</label>
        <input id={phone} name={phone} type="tel" inputMode="tel" autoComplete={section + "tel"} spellCheck={false}
          placeholder="+380 67 123 45 67" required maxLength={24} {...field(scope + ".phone")} />
        {fieldError(scope + ".phone")}
      </div>
    </div>
  );
}

export function CheckoutContacts({ field, fieldError, mailDelivers }: FieldProps & { mailDelivers: boolean }) {
  const [invoice, setInvoice] = useState(false);
  const [otherRecipient, setOtherRecipient] = useState(false);
  return (
    <CheckoutStep id="contacts-title" icon={<UserIcon />} title="Ваші контакти" hint="Вкажіть прізвище та ім’я як у документі">
      <ContactFields field={field} fieldError={fieldError} />
      <div className="field">
        <label htmlFor="email">Електронна пошта {invoice ? "(для рахунку)" : "(необов’язково)"}</label>
        <input id="email" name="email" type="email" autoComplete="email" spellCheck={false} required={invoice} maxLength={200} {...field("customer.email")} />
        {fieldError("customer.email")}
        <p className="field__help">{mailDelivers ? "Надішлемо посилання на сторінку замовлення: там статус, оплата й чеки." : "Для зв’язку щодо замовлення."}</p>
      </div>
      <div className="co-recipient">
        <label className="consent co-recipient__toggle">
          <input type="checkbox" name="invoiceRequested" checked={invoice} onChange={e => setInvoice(e.target.checked)} />
          <span>Потрібен рахунок на оплату</span>
        </label>
        <label className="consent co-recipient__toggle">
          <input type="checkbox" name="noCallback" />
          <span>Не телефонуйте мені для підтвердження замовлення</span>
        </label>
        <label className="consent co-recipient__toggle">
          <input type="checkbox" name="otherRecipient" checked={otherRecipient} onChange={event => setOtherRecipient(event.target.checked)} aria-controls="recipient-fields" aria-expanded={otherRecipient} />
          <span>Замовлення отримає інша людина</span>
        </label>
        <fieldset id="recipient-fields" className="co-recipient__fields" hidden={!otherRecipient} disabled={!otherRecipient}>
          <legend>Контакти отримувача</legend>
          <p className="field__help">Ці дані використаємо для доставки або видачі замовлення.</p>
          <ContactFields recipient field={field} fieldError={fieldError} />
        </fieldset>
      </div>
    </CheckoutStep>
  );
}
