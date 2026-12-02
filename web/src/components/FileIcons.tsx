/** Real file-type icons for the export / import buttons: a page with a folded corner and the format on it. */
function FileIcon({ color, children, size = 20 }: { color: string; children: React.ReactNode; size?: number }) {
  return (
    <svg width={size} height={size} viewBox="0 0 24 24" aria-hidden className="shrink-0">
      <path d="M5 2.5h9.2L19.5 8v12.2a1.3 1.3 0 0 1-1.3 1.3H5.8a1.3 1.3 0 0 1-1.3-1.3V3.8A1.3 1.3 0 0 1 5 2.5z" fill={color} />
      <path d="M14.2 2.5V6.7a1.3 1.3 0 0 0 1.3 1.3h4" fill="#fff" fillOpacity=".35" />
      {children}
    </svg>
  )
}

export const PdfIcon = ({ size }: { size?: number }) => (
  <FileIcon color="#D93025" size={size}>
    <text x="12" y="17.6" textAnchor="middle" fontSize="6.3" fontWeight="800" fontFamily="Arial, Helvetica, sans-serif" fill="#fff">PDF</text>
  </FileIcon>
)

export const ExcelIcon = ({ size }: { size?: number }) => (
  <FileIcon color="#1D6F42" size={size}>
    <path d="M8.6 11.2l6.8 7.6M15.4 11.2l-6.8 7.6" stroke="#fff" strokeWidth="2" strokeLinecap="round" />
  </FileIcon>
)

export const CsvIcon = ({ size }: { size?: number }) => (
  <FileIcon color="#4E5D74" size={size}>
    <text x="12" y="17.6" textAnchor="middle" fontSize="6.3" fontWeight="800" fontFamily="Arial, Helvetica, sans-serif" fill="#fff">CSV</text>
  </FileIcon>
)

export const SqlIcon = ({ size }: { size?: number }) => (
  <FileIcon color="#298DCD" size={size}>
    <text x="12" y="17.6" textAnchor="middle" fontSize="6.3" fontWeight="800" fontFamily="Arial, Helvetica, sans-serif" fill="#fff">SQL</text>
  </FileIcon>
)
