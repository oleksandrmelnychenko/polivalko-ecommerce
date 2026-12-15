type Codes = { internalCode?: string | null; supplierSku?: string | null; sku: string };

export function ProductCodes({ product }: { product: Codes }) {
  const { internalCode, supplierSku, sku } = product;
  return (
    <span className="product-codes" translate="no">
      {internalCode && <span>Код {internalCode}</span>}
      {supplierSku && supplierSku !== internalCode && <span>Арт. {supplierSku}</span>}
      {!internalCode && !supplierSku && sku}
    </span>
  );
}
