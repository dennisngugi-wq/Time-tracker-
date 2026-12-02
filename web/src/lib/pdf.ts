import { jsPDF } from 'jspdf'
import autoTable from 'jspdf-autotable'

type Cell = string | number | null | undefined

/**
 * Branded DDD PDF: company header on every page, title block, professional table
 * (navy header repeated on each page, thin grid, zebra rows, numbers right-aligned), "Page X of Y" footer.
 */
export async function exportPdf(opts: { title: string; subtitle?: string; headers: string[]; rows: Cell[][]; fileName: string; landscape?: boolean; generatedBy?: string }) {
  const doc = new jsPDF({ orientation: opts.landscape === false ? 'portrait' : 'landscape', unit: 'pt', format: 'a4' })
  const W = doc.internal.pageSize.getWidth(), H = doc.internal.pageSize.getHeight()
  const M = 28
  let logo: HTMLImageElement | null = null
  try { logo = await new Promise<HTMLImageElement>((res, rej) => { const i = new Image(); i.onload = () => res(i); i.onerror = rej; i.src = '/ddd-logo.png' }) } catch { /* optional */ }
  const totalPagesExp = '{total_pages}'
  const stamp = new Date().toLocaleString('en-GB', { day: '2-digit', month: 'short', year: 'numeric', hour: '2-digit', minute: '2-digit' })

  const header = () => {
    // steel band with logo + system name (same as the website header)
    doc.setFillColor(105, 142, 163); doc.rect(0, 0, W, 58, 'F')
    doc.setFillColor(63, 128, 173); doc.rect(0, 58, W, 5, 'F')
    doc.setFillColor(171, 43, 43); doc.rect(0, 63, W, 1.5, 'F')
    if (logo) { doc.setFillColor(255, 255, 255); doc.roundedRect(M, 9, 124, 40, 4, 4, 'F'); doc.addImage(logo, 'PNG', M + 5, 13, 114, 32) }
    doc.setTextColor(255, 255, 255)
    doc.setFont('helvetica', 'bold'); doc.setFontSize(16); doc.text('DDD Productivity Report System', W - M, 28, { align: 'right' })
    doc.setFont('helvetica', 'normal'); doc.setFontSize(9); doc.text('Digital Divide Data', W - M, 43, { align: 'right' })
  }
  const footer = (page: number) => {
    doc.setDrawColor(214, 222, 230); doc.setLineWidth(0.6); doc.line(M, H - 30, W - M, H - 30)
    doc.setFont('helvetica', 'normal'); doc.setFontSize(8); doc.setTextColor(110, 120, 130)
    doc.text(`${opts.title} · Generated ${stamp}`, M, H - 17)
    doc.text(`Page ${page} of ${totalPagesExp}`, W - M, H - 17, { align: 'right' })
    doc.text(`© ${new Date().getFullYear()} Digital Divide Data · Confidential`, W / 2, H - 17, { align: 'center' })
  }

  // Title block on page 1
  header()
  doc.setTextColor(26, 43, 92); doc.setFont('helvetica', 'bold'); doc.setFontSize(14)
  doc.text(opts.title, M, 90)
  doc.setFont('helvetica', 'normal'); doc.setFontSize(9); doc.setTextColor(85, 95, 110)
  const meta = [opts.subtitle, `${opts.rows.length.toLocaleString()} rows`, opts.generatedBy && `by ${opts.generatedBy}`].filter(Boolean).join('   |   ')
  doc.text(meta, M, 105)

  // numeric columns (every non-empty value looks like a number / %) are right-aligned
  const numeric = opts.headers.map((_, c) => {
    const vals = opts.rows.map((r) => r[c]).filter((v) => v !== null && v !== undefined && v !== '')
    return vals.length > 0 && vals.every((v) => typeof v === 'number' || /^-?[\d,]+(\.\d+)?%?$/.test(String(v)))
  })
  const columnStyles: Record<number, { halign: 'right' }> = {}
  numeric.forEach((n, i) => { if (n) columnStyles[i] = { halign: 'right' } })

  autoTable(doc, {
    startY: 116,
    head: [opts.headers],
    body: opts.rows.map((r) => r.map((c) => (c == null ? '' : typeof c === 'number' ? c.toLocaleString('en-GB', { maximumFractionDigits: 2 }) : String(c)))),
    theme: 'grid',
    styles: { font: 'helvetica', fontSize: 8, cellPadding: { top: 4, bottom: 4, left: 5, right: 5 }, textColor: [40, 48, 60], lineColor: [214, 222, 230], lineWidth: 0.5, overflow: 'linebreak', valign: 'middle' },
    headStyles: { fillColor: [43, 59, 107], textColor: 255, fontStyle: 'bold', fontSize: 8, halign: 'left', lineColor: [43, 59, 107] },
    alternateRowStyles: { fillColor: [243, 248, 251] },
    columnStyles,
    didParseCell: (d) => { if (d.section === 'head' && numeric[d.column.index]) d.cell.styles.halign = 'right' },
    showHead: 'everyPage',
    margin: { top: 80, left: M, right: M, bottom: 42 },
    didDrawPage: (d) => { if (d.pageNumber > 1) header(); footer(d.pageNumber) },
  })
  if (typeof doc.putTotalPages === 'function') doc.putTotalPages(totalPagesExp)
  doc.save(opts.fileName)
}
