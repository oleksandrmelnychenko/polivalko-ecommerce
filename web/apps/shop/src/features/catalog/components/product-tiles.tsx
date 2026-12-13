import { memo } from "react";
import type { ProductListItem } from "@polivalko/shared/api/types";
import { ProductTile } from "./product-tile";

const Card = memo(ProductTile);

export const ProductTiles = memo(function ProductTiles({ products, columns, priority, listing }: { products: ProductListItem[]; columns?: 2 | 3; priority?: boolean; listing?: boolean }) {
  const classes = ["tiles", columns ? `tiles--${columns}` : "", listing ? "tiles--listing" : ""].filter(Boolean).join(" ");
  return (
    <ul className={classes}>
      {products.map((product, i) => (
        <Card key={product.id} product={product} priority={priority && i < 3} />
      ))}
    </ul>
  );
});
