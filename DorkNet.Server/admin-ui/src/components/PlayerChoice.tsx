import { PlayerCell } from './PlayerAvatar';
import { PlayerPicker, type PickedPlayer } from './PlayerPicker';

// One chosen player in a form: the picker until someone is chosen, then who it is.
export function PlayerChoice({ label, value, onChange, disabled }: {
  label: string;
  value: PickedPlayer | null;
  onChange: (p: PickedPlayer | null) => void;
  disabled?: boolean;
}) {
  return (
    <div>
      <span className="label mb-1 block">{label}</span>
      {value
        ? (
          <div className="flex items-center justify-between gap-3">
            <PlayerCell id={value.id} username={value.username} name={value.name} image={value.image} />
            <button type="button" className="btn-secondary btn-sm" onClick={() => onChange(null)} disabled={disabled}>Choose another</button>
          </div>
        )
        : <PlayerPicker label={label} onPick={onChange} />}
    </div>
  );
}
