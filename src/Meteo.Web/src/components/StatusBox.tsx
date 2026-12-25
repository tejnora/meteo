import { useState, type ReactNode } from 'react';
import { Box, Collapse, Typography } from '@mui/material';
import ExpandMoreIcon from '@mui/icons-material/ExpandMore';

const TONES = {
  normal: { border: 'divider', bg: 'background.paper', text: undefined },
  warning: { border: 'warning.light', bg: 'rgba(237,108,2,0.08)', text: undefined },
  offline: { border: '#E6C200', bg: 'rgba(255,214,0,0.16)', text: undefined },
  error: { border: 'error.light', bg: 'rgba(211,47,47,0.08)', text: 'error.dark' },
} as const;

/**
 * A state box of the panel showing only its first line; a click on it expands the details (saves room, mainly on phones).
 * <paramref name="always"/> stays visible also when collapsed (e.g. the progress of a running update).
 */
export default function StatusBox({ icon, title, tone = 'normal', always, children, sx }: {
  icon: ReactNode;
  title: ReactNode;
  tone?: keyof typeof TONES;
  always?: ReactNode;
  children?: ReactNode;
  sx?: object;
}) {
  const [open, setOpen] = useState(false);
  const t = TONES[tone];
  const expandable = !!children;
  return (
    <Box sx={{ px: 1.25, py: 0.75, borderRadius: 1, border: 1, borderColor: t.border, bgcolor: t.bg, ...sx }}>
      <Box
        role={expandable ? 'button' : undefined}
        aria-expanded={expandable ? open : undefined}
        tabIndex={expandable ? 0 : undefined}
        onClick={() => expandable && setOpen((o) => !o)}
        onKeyDown={(e) => {
          if (expandable && (e.key === 'Enter' || e.key === ' ')) { e.preventDefault(); setOpen((o) => !o); }
        }}
        sx={{ display: 'flex', alignItems: 'center', gap: 0.75, cursor: expandable ? 'pointer' : 'default', userSelect: 'none' }}
      >
        {icon}
        <Typography variant="body2" noWrap sx={{ fontWeight: 600, flex: 1, minWidth: 0, color: t.text }}>
          {title}
        </Typography>
        {expandable && (
          <ExpandMoreIcon fontSize="small" sx={{ color: 'text.secondary', transition: 'transform 0.2s', transform: open ? 'rotate(180deg)' : 'none' }} />
        )}
      </Box>
      {always}
      {expandable && (
        <Collapse in={open} unmountOnExit>
          <Box sx={{ pl: 3.5, pt: 0.25 }}>{children}</Box>
        </Collapse>
      )}
    </Box>
  );
}
