type Codes = { internalCode?: string | null };

export function ProductCodes({ product }: { product: Codes }) {
  if (!product.internalCode) return null;
  return <span className="product-codes" translate="no">Код {product.internalCode}</span>;
}
