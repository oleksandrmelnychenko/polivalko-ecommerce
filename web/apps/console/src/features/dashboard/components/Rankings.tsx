import { ProductCode } from '@/shared/ui/ProductCode'
import { Link, useNavigate } from 'react-router-dom'
import { formatMoney } from '@polivalko/shared/lib/format'
import { thumb } from '@polivalko/shared/lib/images'
import { TableChip } from '@/shared/ui/TableChip'
import type { Dashboard } from '../api/dashboardApi'
import { numberFormat } from '../lib/insights'
import { DashboardCard } from './DashboardCard'

const LOW_STOCK = 3

function StockChip({ stock }: { stock: number }) {
  if (stock <= 0) return <TableChip tone="danger" value="Немає" />
  if (stock <= LOW_STOCK) return <TableChip tone="warning" value={`Мало · ${stock}`} />
  return <span className="app-number">{numberFormat.format(stock)}</span>
}

function ProductName({ id, name, canOpen }: { id: string; name: string; canOpen: boolean }) {
  return canOpen ? (
    <Link className="dash-compact-link" to={`/catalog/products/${id}`} onClick={(e) => e.stopPropagation()}>
      {name}
    </Link>
  ) : (
    <span className="app-cell-title">{name}</span>
  )
}

export function TopProducts({ data, canOpen }: { data: Dashboard; canOpen: boolean }) {
  const navigate = useNavigate()
  return (
    <DashboardCard title="Лідери продажів" aside={<span className="dash-muted">за оборотом після повернень</span>} flush>
      {data.topProducts.length === 0 ? (
        <p className="dash-rank-empty">Продажів за період немає.</p>
      ) : (
        <div className="dash-compact-table-wrap">
          <table className="dash-compact-table">
            <thead>
              <tr>
                <th className="is-center is-tight">#</th>
                <th>Товар</th>
                <th className="is-num">Оборот</th>
                <th className="is-num is-tight">К-сть</th>
              </tr>
            </thead>
            <tbody>
              {data.topProducts.map((product, index) => (
                <tr
                  key={product.productId}
                  className={canOpen ? 'app-row-clickable' : undefined}
                  onClick={canOpen ? () => navigate(`/catalog/products/${product.productId}`) : undefined}
                >
                  <td className="is-center is-tight">
                    <span className="app-number">{index + 1}</span>
                  </td>
                  <td>
                    <div className="dash-compact-prod">
                      {product.imageUrl ? (
                        <img className="dash-thumb-sm" src={thumb(product.imageUrl, 120)} alt="" loading="lazy" width={28} height={28} />
                      ) : (
                        <span className="dash-thumb-sm" aria-hidden="true" />
                      )}
                      <div className="app-cell-stack">
                        <ProductName id={product.productId} name={product.name} canOpen={canOpen} />
                        <ProductCode id={product.productId} />{product.sku && <span className="app-cell-sub">{product.sku}</span>}
                      </div>
                    </div>
                  </td>
                  <td className="is-num">
                    <span className="app-money">{formatMoney(product.revenue)}</span>
                  </td>
                  <td className="is-num is-tight">
                    <span className="app-number">{numberFormat.format(product.quantity)} од.</span>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </DashboardCard>
  )
}

export function LowStock({ data, canOpen }: { data: Dashboard; canOpen: boolean }) {
  const navigate = useNavigate()
  return (
    <DashboardCard
      title="Малі залишки"
      flush
      aside={
        canOpen ? (
          <Link to="/catalog/products?stock=low&visible=true" className="dash-link">
            Усі товари
          </Link>
        ) : null
      }
    >
      {data.lowStock.length === 0 ? (
        <p className="dash-rank-empty">Усі товари в достатній кількості.</p>
      ) : (
        <div className="dash-compact-table-wrap">
          <table className="dash-compact-table">
            <thead>
              <tr>
                <th>Товар</th>
                <th className="is-num is-tight">Залишок</th>
              </tr>
            </thead>
            <tbody>
              {data.lowStock.map((item) => (
                <tr
                  key={item.id}
                  className={canOpen ? 'app-row-clickable' : undefined}
                  onClick={canOpen ? () => navigate(`/catalog/products/${item.id}`) : undefined}
                >
                  <td>
                    <div className="app-cell-stack">
                      <ProductName id={item.id} name={item.name} canOpen={canOpen} />
                      <ProductCode id={item.id} />{item.sku && <span className="app-cell-sub">{item.sku}</span>}
                    </div>
                  </td>
                  <td className="is-num is-tight">
                    <StockChip stock={item.stock} />
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </DashboardCard>
  )
}
