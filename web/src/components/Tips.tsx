const SECTIONS: [string, string[]][] = [
  ['Touch', [
    'Tap: left click. Tap twice: double click.',
    'Hold still, then lift: right click.',
    'Hold still, then move: drag.',
    'Slide one finger: move the pointer.',
    'Two fingers: scroll. Pinch: zoom, then slide two fingers to pan.',
  ]],
  ['Smoother picture', [
    'In Dhurta Host on the PC, set Picture quality to Smooth.',
    'Use 5 GHz Wi-Fi or a strong mobile signal, and turn off any VPN on both devices.',
    'Plug the PC in; battery saver slows it down.',
    'Lower the PC’s display resolution, and close video or animated wallpapers.',
    'Turn the phone sideways and use Full screen.',
  ]],
  ['Stay connected', [
    'Leave “Keep PC and screen awake” on, and keep the lid open.',
    'The link changes when Dhurta Host restarts. Scan the new code.',
  ]],
]

export default function Tips({ onClose }: { onClose: () => void }) {
  return (
    <div className="absolute inset-0 z-30 bg-black/80 flex items-center justify-center p-4">
      <div className="card w-full max-w-sm max-h-full overflow-y-auto space-y-4" role="dialog" aria-label="Tips">
        {SECTIONS.map(([title, tips]) => (
          <div key={title}>
            <h2 className="text-sm font-semibold text-white mb-1.5">{title}</h2>
            <ul className="space-y-1 text-xs text-zinc-400 list-disc pl-4">
              {tips.map((tip) => <li key={tip}>{tip}</li>)}
            </ul>
          </div>
        ))}
        <button type="button" onClick={onClose} className="btn-primary w-full">Close</button>
      </div>
    </div>
  )
}
