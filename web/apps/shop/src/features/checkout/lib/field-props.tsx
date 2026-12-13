import type { Errors, Notice } from "./types";

// Keep validation focused on the field. Server feedback can arrive after the shopper has scrolled away.
export function revealCheckoutFeedback(form: HTMLFormElement, notice: Notice) {
  const invalid = notice.items && form.querySelector<HTMLElement>('[aria-invalid="true"]:enabled');
  if (invalid) invalid.focus();
  else form.querySelector<HTMLElement>("[data-checkout-notice]")?.scrollIntoView({ block: "nearest" });
}

export function fieldProps(errors: Errors) {
  const field = (name: string) => ({
    "aria-invalid": Boolean(errors[name]) || undefined,
    "aria-describedby": errors[name] ? `${name}-error` : undefined,
  });
  const fieldError = (name: string) =>
    errors[name] && (
      <p id={`${name}-error`} className="field__error">
        {errors[name]}
      </p>
    );
  return { field, fieldError };
}

export type FieldProps = ReturnType<typeof fieldProps>;
