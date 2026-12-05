import { useCallback, useEffect, useState } from 'react'
import { apiRequest, UnauthorizedError } from './auth'

interface Product {
  id: number
  name: string
  category: string
  type: string
  price: number
  stock: number
}

interface Order {
  orderId: number
  userId: string
  productId: number
  quantity: number
  price: number
  timestamp: number
  status: string
}

interface Draft {
  price: string
  stockDelta: string
}

interface AdminConsoleProps {
  onBack: () => void
  onUnauthorized: () => void
}

const REFRESH_INTERVAL_MS = 5000

const buttonStyle: React.CSSProperties = {
  padding: '8px 12px',
  border: '1px solid var(--border)',
  borderRadius: 3,
  background: 'var(--card)',
  color: 'var(--fg)',
  cursor: 'pointer',
  fontFamily: 'inherit',
  fontSize: 12,
}

const inputStyle: React.CSSProperties = {
  width: 84,
  padding: '6px 8px',
  border: '1px solid var(--border)',
  borderRadius: 3,
  background: 'var(--bg)',
  color: 'var(--fg)',
  fontFamily: 'inherit',
  fontSize: 12,
}

const tableHeaderStyle: React.CSSProperties = {
  textAlign: 'left',
  padding: '10px 12px',
  borderBottom: '1px solid var(--border)',
  color: 'var(--muted)',
  fontSize: 10,
  fontWeight: 600,
  whiteSpace: 'nowrap',
}

const STATUS_COLORS: Record<string, string> = {
  RESERVED: 'var(--success)',
  PUBLISHED: 'var(--success)',
  FAILED: 'var(--danger)',
  CANCELLED: 'var(--muted)',
}

export default function AdminConsole({ onBack, onUnauthorized }: AdminConsoleProps) {
  const [inventory, setInventory] = useState<Product[]>([])
  const [orders, setOrders] = useState<Order[]>([])
  const [loading, setLoading] = useState(true)
  const [autoRefresh, setAutoRefresh] = useState(true)
  const [drafts, setDrafts] = useState<Record<number, Draft>>({})
  const [savingId, setSavingId] = useState<number | null>(null)
  const [orderFilter, setOrderFilter] = useState('')
  const [message, setMessage] = useState('')
  const [error, setError] = useState('')

  const handleError = useCallback((err: unknown, fallback: string) => {
    if (err instanceof UnauthorizedError) {
      onUnauthorized()
      return
    }
    setMessage('')
    setError(err instanceof Error ? err.message : fallback)
  }, [onUnauthorized])

  const refresh = useCallback(async () => {
    setLoading(true)
    try {
      const [products, allOrders] = await Promise.all([
        apiRequest<Product[]>('/api/products'),
        apiRequest<Order[]>('/api/admin/orders'),
      ])
      setInventory(products)
      setOrders(allOrders)
    } catch (err) {
      handleError(err, 'Unable to load admin data.')
    } finally {
      setLoading(false)
    }
  }, [handleError])

  useEffect(() => {
    void refresh()
    if (!autoRefresh) return
    const timer = setInterval(() => void refresh(), REFRESH_INTERVAL_MS)
    return () => clearInterval(timer)
  }, [refresh, autoRefresh])

  function updateDraft(productId: number, patch: Partial<Draft>) {
    setDrafts(current => ({
      ...current,
      [productId]: { ...(current[productId] ?? { price: '', stockDelta: '' }), ...patch },
    }))
  }

  async function saveProduct(product: Product) {
    const draft = drafts[product.id]
    if (!draft) return

    const body: { stockDelta?: number; price?: number } = {}
    if (draft.stockDelta.trim() !== '') {
      const delta = Number(draft.stockDelta)
      if (!Number.isInteger(delta) || delta === 0) {
        setError('Stock change must be a non-zero whole number (negative to remove units).')
        return
      }
      body.stockDelta = delta
    }
    if (draft.price.trim() !== '') {
      const price = Number(draft.price)
      if (!Number.isFinite(price) || price < 0) {
        setError('Price must be a non-negative number.')
        return
      }
      if (price !== product.price) body.price = price
    }
    if (body.stockDelta === undefined && body.price === undefined) {
      setDrafts(({ [product.id]: _, ...rest }) => rest)
      return
    }

    setSavingId(product.id)
    setError('')
    try {
      const updated = await apiRequest<Product>(`/api/admin/products/${product.id}`, {
        method: 'PATCH',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(body),
      })
      setInventory(current => current.map(p => (p.id === updated.id ? updated : p)))
      setDrafts(({ [product.id]: _, ...rest }) => rest)
      setMessage(`${updated.name}: ${updated.stock} in stock at $${updated.price.toFixed(2)}`)
    } catch (err) {
      handleError(err, `Unable to update ${product.name}.`)
    } finally {
      setSavingId(null)
    }
  }

  const totalUnits = inventory.reduce((total, product) => total + product.stock, 0)
  const outOfStock = inventory.filter(product => product.stock === 0).length
  const activeOrders = orders.filter(order => order.status !== 'CANCELLED' && order.status !== 'FAILED')
  const revenue = activeOrders.reduce((total, order) => total + order.price * order.quantity, 0)
  const productName = (productId: number) =>
    inventory.find(product => product.id === productId)?.name ?? `Product ${productId}`

  const filter = orderFilter.trim().toLowerCase()
  const visibleOrders = filter
    ? orders.filter(order =>
        order.userId.toLowerCase().includes(filter) ||
        order.status.toLowerCase().includes(filter) ||
        String(order.orderId) === filter ||
        productName(order.productId).toLowerCase().includes(filter))
    : orders

  return (
    <main style={{ maxWidth: 1200, margin: '0 auto', padding: '32px 24px 72px' }}>
      <button onClick={onBack} style={{ ...buttonStyle, marginBottom: 24 }}>
        ← Storefront
      </button>

      <div style={{ display: 'flex', alignItems: 'flex-end', justifyContent: 'space-between', gap: 20, flexWrap: 'wrap', marginBottom: 28 }}>
        <div>
          <div className="mono" style={{ color: 'var(--accent)', fontSize: 10, marginBottom: 8 }}>OPERATIONS / ADMIN</div>
          <h1 style={{ fontSize: 28, fontWeight: 600, margin: 0 }}>Admin console</h1>
          <p style={{ color: 'var(--muted)', fontSize: 13, margin: '7px 0 0' }}>Live inventory and customer order overview</p>
        </div>
        <div style={{ display: 'flex', alignItems: 'center', gap: 12 }}>
          <label style={{ display: 'flex', alignItems: 'center', gap: 6, fontSize: 12, color: 'var(--muted)', cursor: 'pointer' }}>
            <input type="checkbox" checked={autoRefresh} onChange={e => setAutoRefresh(e.target.checked)} />
            Auto-refresh ({REFRESH_INTERVAL_MS / 1000}s)
          </label>
          <button onClick={() => void refresh()} disabled={loading} style={{ ...buttonStyle, opacity: loading ? 0.6 : 1 }}>
            {loading ? 'Refreshing…' : '↻ Refresh'}
          </button>
        </div>
      </div>

      <div style={{ display: 'grid', gridTemplateColumns: 'repeat(auto-fit, minmax(150px, 1fr))', borderTop: '1px solid var(--border)', borderBottom: '1px solid var(--border)', marginBottom: 36 }}>
        {[
          { label: 'PRODUCTS', value: inventory.length.toLocaleString() },
          { label: 'UNITS AVAILABLE', value: totalUnits.toLocaleString() },
          { label: 'OUT OF STOCK', value: outOfStock.toLocaleString() },
          { label: 'ACTIVE ORDERS', value: activeOrders.length.toLocaleString() },
          { label: 'RESERVED REVENUE', value: `$${revenue.toLocaleString('en-US', { minimumFractionDigits: 2 })}` },
        ].map(stat => (
          <div key={stat.label} style={{ padding: '18px 16px', borderRight: '1px solid var(--border)' }}>
            <div className="mono" style={{ color: 'var(--muted)', fontSize: 10, marginBottom: 8 }}>{stat.label}</div>
            <div className="mono" style={{ fontSize: 22, fontWeight: 600 }}>{stat.value}</div>
          </div>
        ))}
      </div>

      {(message || error) && (
        <div role="status" style={{ display: 'flex', justifyContent: 'space-between', gap: 12, padding: '11px 14px', marginBottom: 20, border: `1px solid ${error ? 'var(--danger)' : 'var(--success)'}`, color: error ? 'var(--danger)' : 'var(--success)', fontSize: 12 }}>
          <span>{error || message}</span>
          <button onClick={() => { setError(''); setMessage('') }} style={{ background: 'none', border: 'none', color: 'inherit', cursor: 'pointer', fontSize: 14, lineHeight: 1 }}>×</button>
        </div>
      )}

      <section style={{ marginBottom: 40 }}>
        <div style={{ marginBottom: 12 }}>
          <h2 style={{ fontSize: 17, fontWeight: 600, margin: 0 }}>Inventory</h2>
          <p style={{ color: 'var(--muted)', fontSize: 12, margin: '5px 0 0' }}>
            Changes apply immediately to the running sale. Stock is adjusted by a delta so concurrent orders are never overwritten.
          </p>
        </div>
        <div style={{ overflowX: 'auto', borderTop: '1px solid var(--border)', borderBottom: '1px solid var(--border)' }}>
          <table style={{ width: '100%', borderCollapse: 'collapse', minWidth: 860 }}>
            <thead>
              <tr>
                {['ID', 'Product', 'Category', 'Available', 'Add / remove units', 'Unit price', ''].map(label => (
                  <th key={label} style={tableHeaderStyle}>{label.toUpperCase()}</th>
                ))}
              </tr>
            </thead>
            <tbody>
              {loading && inventory.length === 0 ? (
                <tr><td colSpan={7} style={{ padding: 24, textAlign: 'center', color: 'var(--muted)', fontSize: 13 }}>Loading inventory…</td></tr>
              ) : inventory.length === 0 ? (
                <tr><td colSpan={7} style={{ padding: 24, textAlign: 'center', color: 'var(--muted)', fontSize: 13 }}>No inventory found.</td></tr>
              ) : inventory.map(product => {
                const draft = drafts[product.id]
                const saving = savingId === product.id
                return (
                  <tr key={product.id} style={{ borderTop: '1px solid var(--border)' }}>
                    <td className="mono" style={{ padding: '12px', color: 'var(--muted)', fontSize: 11 }}>{product.id}</td>
                    <td style={{ padding: '12px', fontSize: 13, fontWeight: 500 }}>{product.name}</td>
                    <td style={{ padding: '12px', color: 'var(--muted)', fontSize: 12 }}>{product.category}</td>
                    <td className="mono" style={{ padding: '12px', fontSize: 12, color: product.stock === 0 ? 'var(--danger)' : 'var(--fg)', fontWeight: 600 }}>
                      {product.stock === 0 ? 'SOLD OUT' : product.stock.toLocaleString()}
                    </td>
                    <td style={{ padding: '8px 12px' }}>
                      <input
                        type="number"
                        step={1}
                        placeholder="e.g. 50 or -5"
                        aria-label={`Stock change for ${product.name}`}
                        value={draft?.stockDelta ?? ''}
                        onChange={e => updateDraft(product.id, { stockDelta: e.target.value })}
                        onKeyDown={e => { if (e.key === 'Enter') void saveProduct(product) }}
                        style={{ ...inputStyle, width: 110 }}
                      />
                    </td>
                    <td style={{ padding: '8px 12px' }}>
                      <input
                        type="number"
                        min={0}
                        step="0.01"
                        aria-label={`Price for ${product.name}`}
                        value={draft?.price ?? ''}
                        placeholder={product.price.toFixed(2)}
                        onChange={e => updateDraft(product.id, { price: e.target.value })}
                        onKeyDown={e => { if (e.key === 'Enter') void saveProduct(product) }}
                        style={inputStyle}
                      />
                    </td>
                    <td style={{ padding: '8px 12px', whiteSpace: 'nowrap' }}>
                      <button
                        onClick={() => void saveProduct(product)}
                        disabled={!draft || saving}
                        style={{ ...buttonStyle, padding: '6px 12px', background: draft ? 'var(--accent)' : 'var(--card)', color: draft ? 'var(--accent-fg)' : 'var(--muted)', borderColor: draft ? 'var(--accent)' : 'var(--border)', opacity: saving ? 0.6 : 1, cursor: draft ? 'pointer' : 'default' }}
                      >
                        {saving ? 'Saving…' : 'Apply'}
                      </button>
                    </td>
                  </tr>
                )
              })}
            </tbody>
          </table>
        </div>
      </section>

      <section>
        <div style={{ display: 'flex', alignItems: 'flex-end', justifyContent: 'space-between', gap: 16, flexWrap: 'wrap', marginBottom: 12 }}>
          <div>
            <h2 style={{ fontSize: 17, fontWeight: 600, margin: 0 }}>All orders</h2>
            <p style={{ color: 'var(--muted)', fontSize: 12, margin: '5px 0 0' }}>
              {visibleOrders.length === orders.length ? `${orders.length} orders` : `${visibleOrders.length} of ${orders.length} orders`} from every customer account
            </p>
          </div>
          <input
            type="search"
            placeholder="Filter by customer, product, status, order ID"
            value={orderFilter}
            onChange={e => setOrderFilter(e.target.value)}
            style={{ ...inputStyle, width: 300 }}
          />
        </div>
        <div style={{ overflowX: 'auto', borderTop: '1px solid var(--border)', borderBottom: '1px solid var(--border)' }}>
          <table style={{ width: '100%', borderCollapse: 'collapse', minWidth: 720 }}>
            <thead>
              <tr>
                {['Order ID', 'Customer', 'Product', 'Qty', 'Total', 'Status'].map(label => (
                  <th key={label} style={tableHeaderStyle}>{label.toUpperCase()}</th>
                ))}
              </tr>
            </thead>
            <tbody>
              {loading && orders.length === 0 ? (
                <tr><td colSpan={6} style={{ padding: 24, textAlign: 'center', color: 'var(--muted)', fontSize: 13 }}>Loading orders…</td></tr>
              ) : visibleOrders.length === 0 ? (
                <tr><td colSpan={6} style={{ padding: 24, textAlign: 'center', color: 'var(--muted)', fontSize: 13 }}>No orders found.</td></tr>
              ) : visibleOrders.map(order => (
                <tr key={`${order.userId}-${order.orderId}`} style={{ borderTop: '1px solid var(--border)' }}>
                  <td className="mono" style={{ padding: '12px', color: 'var(--muted)', fontSize: 11 }}>{order.orderId}</td>
                  <td style={{ padding: '12px', fontSize: 12 }}>{order.userId}</td>
                  <td style={{ padding: '12px', fontSize: 12 }}>{productName(order.productId)}</td>
                  <td className="mono" style={{ padding: '12px', fontSize: 12 }}>{order.quantity}</td>
                  <td className="mono" style={{ padding: '12px', fontSize: 12 }}>${(order.price * order.quantity).toFixed(2)}</td>
                  <td style={{ padding: '12px', fontSize: 10, fontWeight: 600, color: STATUS_COLORS[order.status] ?? 'var(--fg)' }}>{order.status}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </section>
    </main>
  )
}
