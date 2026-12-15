type Codes = { supplierSku?: string | null };

export function ProductCodes({ product }: { product: Codes }) {
  if (!product.supplierSku) return null;
  return <span className="product-codes" translate="no">Арт. {product.supplierSku}</span>;
}
