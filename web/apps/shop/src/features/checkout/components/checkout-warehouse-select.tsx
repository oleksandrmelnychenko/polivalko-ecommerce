import { useMemo } from "react";
import type { Settlement, Warehouse } from "@polivalko/shared/api/types";
import { DropdownSelect, type DropdownOption } from "@/shared/ui/dropdown-select";
import type { FieldProps } from "../lib/field-props";
import type { WarehouseStatus } from "../hooks/use-delivery-point";

const GROUPS = [
  { type: "branch", label: "Відділення" },
  { type: "postomat", label: "Поштомати" },
];

const KNOWN_TYPES = new Set(GROUPS.map((g) => g.type));

function toOption(w: Warehouse, groupLabel: string): DropdownOption<string> {
  return {
    value: w.ref,
    label: `${w.name}, ${w.address}`,
    group: groupLabel,
    code: w.number ? String(w.number) : undefined,
    keywords: `${groupLabel} №${w.number ?? ""} ${w.name} ${w.address}`,
  };
}

export function CheckoutWarehouseSelect({
  branchOnly = false,
  settlement,
  warehouses,
  warehouseStatus,
  retryWarehouses,
  warehouseRef,
  setWarehouseRef,
  field,
  fieldError,
}: FieldProps & {
  branchOnly?: boolean;
  settlement: Settlement | null;
  warehouses: Warehouse[];
  warehouseStatus: WarehouseStatus;
  retryWarehouses: () => void;
  warehouseRef: string;
  setWarehouseRef: (ref: string) => void;
}) {
  const options = useMemo(() => {
    const known = GROUPS.flatMap((group) =>
      warehouses.filter((w) => w.type?.toLowerCase() === group.type).map((w) => toOption(w, group.label)),
    );
    const other = warehouses
      .filter((w) => !KNOWN_TYPES.has((w.type ?? "").toLowerCase()))
      .map((w) => toOption(w, "Інші пункти"));
    return [...known, ...other];
  }, [warehouses]);

  return (
    <div className="field">
      <label htmlFor="warehouse">{branchOnly ? "Відділення" : "Відділення або поштомат"}</label>
      <DropdownSelect
        id="warehouse"
        variant="field"
        value={warehouseRef}
        options={options}
        onChange={setWarehouseRef}
        placeholder={!settlement ? "Спершу оберіть населений пункт" : warehouseStatus === "loading" ? "Завантажуємо відділення…" : "Оберіть зі списку"}
        searchable={options.length > 1}
        searchPlaceholder="Номер або вулиця"
        disabled={!settlement || !options.length}
        {...field("delivery.warehouseRef")}
      />
      {fieldError("delivery.warehouseRef")}
      {warehouseStatus === "error" && (
        <p role="alert" className="field__error">
          Не вдалося завантажити відділення.{" "}
          <button type="button" className="link" onClick={retryWarehouses}>
            Повторити завантаження відділень
          </button>
        </p>
      )}
      {warehouseStatus === "ready" && options.length === 0 && (
        <p role="status" className="field__help">
          У цьому населеному пункті немає доступних {branchOnly ? "відділень" : "відділень або поштоматів"}.
        </p>
      )}
    </div>
  );
}
