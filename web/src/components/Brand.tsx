export default function Brand({ size = 'sm' }: { size?: 'sm' | 'lg' }) {
  const lg = size === 'lg'
  return (
    <span className={`inline-flex items-center gap-2 whitespace-nowrap font-semibold tracking-tight text-white ${lg ? 'text-2xl' : 'text-sm'}`}>
      <img src="/brand/mark.png" alt="" width={lg ? 56 : 24} height={lg ? 56 : 24} />
      <span>Dhurta <span className="brand-text">Host</span></span>
    </span>
  )
}
