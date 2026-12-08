namespace Tourenplaner.CSharp.App.Views.Sections;

internal sealed record MapViewport(double Longitude, double Latitude, double Zoom, double Bearing, double Pitch);

internal static class MapHtmlDocumentBuilder
{
    public static string Build(
        string? tomTomApiKey,
        bool tomTomShowTrafficFlow,
        bool tomTomEnableTileCache,
        string? mapOverlayStyle,
        bool mapOverlayShowTrafficIncidents,
        bool mapOverlayShowRoadLabels,
        bool mapOverlayShowPoi,
        bool mapOverlayUseVehicleDimensions,
        bool mapOverlayUseVehicleWeightRestrictions,
        bool mapOverlayUseDepartAtTraffic,
        bool mapOverlayAvoidFerries,
        double pinInfoCardScale,
        int currentRouteAppliedMaxSpeedKmh,
        MapViewport? viewport = null)
    {
        var normalizedPinInfoCardScale = pinInfoCardScale is >= 0.7d and <= 1.8d
            ? pinInfoCardScale
            : 1.0d;
        var pinInfoCardScaleToken = normalizedPinInfoCardScale.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var mapOptionsButtonContent = BuildMapOptionsButtonContent();
        var fleetTracksButtonContent = BuildFleetTracksButtonContent();
        var infoIconLocation = BuildInfoCardIconDataUri(
            "1.svg",
            "<svg width='18' height='18' viewBox='0 0 24 24' fill='none' xmlns='http://www.w3.org/2000/svg'><path d='M12 22C12 22 19 15.5 19 9.5C19 5.36 15.87 2 12 2C8.13 2 5 5.36 5 9.5C5 15.5 12 22 12 22Z' fill='#1D9BF0'/><circle cx='12' cy='9.5' r='2.7' fill='white'/></svg>");
        var infoIconProducts = BuildInfoCardIconDataUri(
            "2.svg",
            "<svg width='18' height='18' viewBox='0 0 24 24' fill='none' xmlns='http://www.w3.org/2000/svg'><path d='M12 2.75L20.5 7.25V16.75L12 21.25L3.5 16.75V7.25L12 2.75Z' stroke='#16A34A' stroke-width='1.8' stroke-linejoin='round'/><path d='M3.8 7.45L12 11.85L20.2 7.45' stroke='#16A34A' stroke-width='1.8' stroke-linejoin='round'/><path d='M12 11.85V20.7' stroke='#16A34A' stroke-width='1.8' stroke-linecap='round'/><path d='M8.3 5L16.4 9.2' stroke='#16A34A' stroke-width='1.8' stroke-linecap='round'/></svg>");
        var infoIconWeight = BuildInfoCardIconDataUri(
            "3.svg",
            "<svg width='18' height='18' viewBox='0 0 24 24' fill='none' xmlns='http://www.w3.org/2000/svg'><path d='M9.2 7.8C9.2 5.8 10.45 4.4 12 4.4C13.55 4.4 14.8 5.8 14.8 7.8' stroke='#6D5CE7' stroke-width='1.8' stroke-linecap='round'/><path d='M6.6 8.2H17.4L19.6 20H4.4L6.6 8.2Z' fill='#6D5CE7'/><text x='12' y='16.2' text-anchor='middle' font-size='5.2' font-family='Arial, sans-serif' font-weight='700' fill='white'>kg</text></svg>");

        var template = """
               <!doctype html>
               <html>
               <head>
                 <meta charset="utf-8" />
                 <meta name="viewport" content="width=device-width, initial-scale=1.0" />
                 <style>
                   html, body, #map { height: 100%; margin: 0; padding: 0; }
                   html, body { --map-corner-radius: 14px; border-radius: var(--map-corner-radius); overflow: hidden; }
                   #map .mapboxgl-ctrl-bottom-left > .mapboxgl-ctrl-attrib {
                     border-radius: var(--map-corner-radius);
                   }
                   #map .mapboxgl-ctrl-bottom-left > .mapboxgl-ctrl-attrib:not(.mapboxgl-compact) {
                     padding-inline: 10px;
                   }
                   body { font-family: Segoe UI, sans-serif; background: transparent; }
                   #map { background: #f8fafc; }
                   .status { position: absolute; left: auto !important; top: auto !important; right: 10px !important; bottom: 44px !important; z-index: 1000; display: none; background: rgba(255,255,255,.96); border: 1px solid #fca5a5; border-radius: 8px; padding: 6px 8px; font-size: 12px; color: #b91c1c; }
                   .status.visible { display: block; }
                   .gawela-pin-wrap { position: relative; width: 28px; height: 28px; transform-origin: center bottom; transform: scale(var(--gawela-pin-scale, 1.1)); }
                  .gawela-pin-highlight-ring { position: absolute; left: -2px; top: -2px; width: 32px; height: 32px; border-radius: 50%; pointer-events: none; opacity: 0; transform: scale(0.94); transition: opacity .12s ease, transform .12s ease; box-shadow: 0 0 0 3px rgba(255,255,255,.96), 0 0 0 5px rgba(15,23,42,.24), 0 0 10px rgba(15,23,42,.18), 0 6px 14px rgba(15,23,42,.28); z-index: 0; }
                  .gawela-pin-highlighted .gawela-pin-highlight-ring,
                  .gawela-pin-selected .gawela-pin-highlight-ring { opacity: 1; transform: scale(1); }
                  .gawela-pin { width: 20px; height: 20px; position: absolute; left: 4px; top: 4px; border: 2px solid #ffffff; box-shadow: 0 1px 4px rgba(0,0,0,.35); overflow: hidden; box-sizing: border-box; z-index: 1; }
                  .gawela-pin-circle { border-radius: 50%; }
                  .gawela-pin-square { border-radius: 4px; }
                  .gawela-pin-triangle { width: 0; height: 0; left: 2px; top: 2px; border-left: 12px solid transparent; border-right: 12px solid transparent; border-bottom: 22px solid #2563EB; border-top: 0; background: transparent; border-radius: 0; box-shadow: none; }
                  .gawela-pin-triangle-outline { position: absolute; width: 0; height: 0; left: 0; top: 0; border-left: 14px solid transparent; border-right: 14px solid transparent; border-bottom: 26px solid #ffffff; z-index: 1; }
                  .gawela-pin-pattern { position: absolute; inset: 0; pointer-events: none; overflow: hidden; border-radius: inherit; z-index: 1; }
                  .gawela-pin-pattern-triangle { position: absolute; left: 4px; top: 4px; width: 20px; height: 18px; pointer-events: none; overflow: hidden; z-index: 1; clip-path: polygon(50% 0, 0 100%, 100% 100%); }
                  .gawela-pin-pattern-fill { width: 100%; height: 100%; border-radius: inherit; background: linear-gradient(135deg, rgba(255,255,255,0) 0 37%, rgba(255,255,255,0.98) 37% 43%, rgba(255,255,255,0) 43% 57%, rgba(255,255,255,0.98) 57% 63%, rgba(255,255,255,0) 63% 100%); background-position: center; background-repeat: no-repeat; }
                  .gawela-pin-label { position: absolute; left: 4px; top: 4px; width: 20px; height: 20px; display: flex; align-items: center; justify-content: center; color: #ffffff; font-size: 11px; line-height: 1; font-weight: 700; text-transform: uppercase; text-shadow: 0 1px 2px rgba(15,23,42,.45); pointer-events: none; z-index: 2; }
                  .gawela-pin-label-triangle { left: 2px; top: 5px; width: 24px; height: 18px; }
                  .gawela-pin-new-ring { position: absolute; left: -5px; top: -5px; width: 38px; height: 38px; box-sizing: border-box; border: 2px solid #0891b2; border-radius: 50%; pointer-events: none; z-index: 0; }
                  .gawela-pin-new-badge { position: absolute; left: 50%; top: 36px; transform: translateX(-50%); min-width: 29px; height: 14px; padding: 0 3px; box-sizing: border-box; border-radius: 4px; background: #0e7490; color: #ffffff; font: 800 9px/14px Segoe UI,sans-serif; text-align: center; white-space: nowrap; z-index: 7; pointer-events: none; box-shadow: 0 0 0 1px #ffffff; }
                  .gawela-pin-badges { position: absolute; right: -2px; top: -2px; display: flex; }
                  .gawela-pin-badge { width: 9px; height: 9px; border-radius: 50%; border: 2px solid #ffffff; box-shadow: 0 0 0 1px rgba(30,41,59,0.55); }
                   .gawela-pin-badge-aviso-none { background: #64748b; color: #ffffff; }
                  .gawela-pin-badge-aviso-partial { background: #f59e0b; color: #ffffff; }
                  .gawela-pin-badge-aviso-full { background: #16a34a; color: #ffffff; }
                  .gawela-pin-badge-assigned { background: #64748b; color: #ffffff; }
                  .gawela-pin-prepayment-badge { position: absolute; left: -4px; bottom: -1px; width: 14px; height: 14px; border-radius: 50%; background: #111827; border: 2px solid #ffffff; color: #ffffff; font-size: 9px; font-weight: 800; line-height: 14px; text-align: center; box-shadow: 0 1px 4px rgba(15,23,42,.34); z-index: 3; pointer-events: none; }
                  .gawela-pin-cluster-badge { position: absolute; right: -11px; top: -11px; min-width: 20px; height: 20px; padding: 0 5px; box-sizing: border-box; border-radius: 10px; display: flex; align-items: center; justify-content: center; background: #172554; border: 2px solid #ffffff; color: #ffffff; font: 800 11px/1 Segoe UI,sans-serif; box-shadow: 0 1px 5px rgba(15,23,42,.45); z-index: 6; pointer-events: none; }
                  .gawela-pin-dimmed { opacity: .70; }
                   .gawela-company-marker { width: 22px; height: 22px; border-radius: 50%; background: #0f766e; border: 2px solid #ffffff; box-shadow: 0 1px 4px rgba(0,0,0,.28); display: flex; align-items: center; justify-content: center; }
                   .gawela-company-marker svg { width: 12px; height: 12px; fill: #ffffff; display: block; }
                   .map-zoom-controls { position: absolute; right: 12px; top: 60px; z-index: 1350; display: flex; flex-direction: column; overflow: hidden; border: 1px solid #cbd5e1; border-radius: 10px; box-shadow: 0 4px 14px rgba(15,23,42,.18); }
                   .map-zoom-button { width: 40px; height: 40px; padding: 0; border: 0; background: rgba(255,255,255,.96); color: #0f172a; cursor: pointer; font: 600 26px/1 Segoe UI, sans-serif; display: flex; align-items: center; justify-content: center; }
                   .map-zoom-button + .map-zoom-button { border-top: 1px solid #cbd5e1; }
                   .map-zoom-button:hover { background: #e9edf6; }
                   .map-zoom-button:active { opacity: .82; }
                   .map-north-button { font-size: 16px; gap: 2px; }
                   .map-style-switch { position: absolute; right: 12px; bottom: 10px; z-index: 1350; display: inline-flex; gap: 3px; padding: 4px; border: 1px solid #cbd5e1; border-radius: 10px; background: rgba(255,255,255,.96); box-shadow: 0 4px 14px rgba(15,23,42,.18); }
                   .map-style-switch-button { min-width: 62px; height: 28px; padding: 0 10px; border: 0; border-radius: 7px; background: transparent; color: #334155; cursor: pointer; font: 600 12px/1 Segoe UI, sans-serif; }
                   .map-style-switch-button:hover { background: #f1f5f9; }
                   .map-style-switch-button.active { background: #800080; color: #ffffff; box-shadow: 0 1px 3px rgba(88,28,135,.28); }
                   .map-top-controls { position: absolute; right: 12px; top: 12px; z-index: 1350; display: inline-flex; align-items: center; gap: 8px; }
                   .speed-limit-badge { width: 40px; height: 40px; min-width: 40px; min-height: 40px; border-radius: 50%; background: #ffffff; border: 5px solid #e30613; box-shadow: 0 4px 14px rgba(15,23,42,.18); display: inline-flex; align-items: center; justify-content: center; box-sizing: border-box; }
                   .speed-limit-badge.hidden { display: none !important; }
                   .speed-limit-badge span { display: block; font-size: 17px; line-height: 1; font-weight: 900; color: #000000; letter-spacing: -0.04em; }
                   .map-options-toggle { border: 1px solid #cbd5e1; background: rgba(255,255,255,.96); border-radius: 10px; padding: 0; font-size: 12px; color: #0f172a; cursor: pointer; font-weight: 600; box-shadow: 0 4px 14px rgba(15,23,42,.18); display: inline-flex; align-items: center; justify-content: center; width: 40px; height: 40px; min-width: 40px; min-height: 40px; }
                   .map-options-toggle.hidden { display: none !important; }
                   .map-options-toggle:hover { background: #e9edf6; border-color: #bac4d4; }
                   .map-options-toggle:active { opacity: .82; }
                   .details-toggle { border: 1px solid #cbd5e1; background: rgba(255,255,255,.96); border-radius: 10px; color: #475569; cursor: pointer; display: none; align-items: center; justify-content: center; width: 40px; height: 40px; min-width: 40px; min-height: 40px; box-shadow: 0 4px 14px rgba(15,23,42,.18); padding: 0; font-family: 'Segoe MDL2 Assets'; font-size: 14px; line-height: 1; }
                   .details-toggle.visible { display: inline-flex; }
                   .details-toggle:hover { background: #e9edf6; border-color: #bac4d4; }
                   .details-toggle:active { opacity: .82; }
                   .map-options-toggle img { display: block; width: 20px; height: 20px; object-fit: contain; }
                   .map-options-toggle svg { display: block; width: 20px; height: 20px; fill: #0f172a; }
                   .map-options-overlay { position: absolute; right: 8px; top: 8px; bottom: 8px; width: min(340px, calc(84vw - 8px)); z-index: 1500; background: rgba(255,255,255,.98); border: 1px solid #dbe3ee; border-radius: 18px; transform: translateX(calc(100% + 10px)); transition: transform .22s ease; box-shadow: -10px 0 28px rgba(15,23,42,.16); display: flex; flex-direction: column; overflow: hidden; }
                   .map-options-overlay.open { transform: translateX(0); }
                   .fleet-tracks-toggle { border: 1px solid #cbd5e1; background: rgba(255,255,255,.96); border-radius: 10px; padding: 0; color: #0f172a; cursor: pointer; font-size: 18px; box-shadow: 0 4px 14px rgba(15,23,42,.18); display: none; align-items: center; justify-content: center; width: 40px; height: 40px; min-width: 40px; min-height: 40px; }
                   .fleet-tracks-toggle.visible { display: inline-flex; }
                   .fleet-tracks-toggle img { display: block; width: 28px; height: 28px; object-fit: contain; }
                   .fleet-tracks-overlay { position: absolute; right: 58px; top: 8px; width: min(500px, calc(92vw - 66px)); max-height: calc(100% - 16px); z-index: 1500; background: rgba(255,255,255,.98); border: 1px solid #dbe3ee; border-radius: 16px; box-shadow: -10px 0 28px rgba(15,23,42,.16); display: none; overflow: visible; }
                   .fleet-tracks-overlay.open { display: block; }
                   .fleet-tracks-overlay .map-options-header { padding: 12px 14px 8px; }
                   .fleet-tracks-overlay .map-options-title { font-size: 22px; }
                   .fleet-tracks-content { padding: 8px 14px 14px; max-height: calc(100vh - 90px); overflow-y: auto; }
                   .fleet-tracks-content .map-option-section { margin-top: 10px; }
                   .fleet-tracks-content .map-option-section h4 { margin-bottom: 6px; }
                   .fleet-tracks-content select, .fleet-tracks-content input { width: 100%; box-sizing: border-box; border: 1px solid #cbd5e1; border-radius: 8px; padding: 7px 8px; color: #0f172a; background: #fff; font: 13px Segoe UI,sans-serif; }
                   @supports (appearance: base-select) and selector(::picker(select)) {
                     #fleetTrackVehicle, #fleetTrackVehicle::picker(select) { appearance: base-select; }
                     #fleetTrackVehicle::picker(select) {
                       box-sizing: border-box; width: anchor-size(width); max-height: 260px; margin-block: 2px;
                       padding: 4px; border: 1px solid #b7c3d4; border-radius: 12px;
                       background: #fff; color: #0f172a; box-shadow: 0 2px 6px rgba(15,23,42,.08);
                       font: 13px Segoe UI,sans-serif;
                     }
                     #fleetTrackVehicle option {
                       box-sizing: border-box; min-height: 30px; margin: 2px; padding: 7px 12px;
                       border-radius: 8px; color: #0f172a; font-weight: 400;
                     }
                     #fleetTrackVehicle option:hover, #fleetTrackVehicle option:focus-visible { background: #f7faff; }
                     #fleetTrackVehicle option:checked { background: #f4f8ff; }
                     #fleetTrackVehicle option::checkmark { display: none; }
                   }
                   .fleet-date-picker-wrap { position: relative; }
                   .fleet-date-button { width: 100%; box-sizing: border-box; border: 1px solid #b8c7dd; border-radius: 8px; padding: 8px 9px; color: #1e293b; background: #fff; font: 13px Segoe UI,sans-serif; text-align: left; cursor: pointer; display: flex; align-items: center; justify-content: space-between; }
                   .fleet-date-button:hover, .fleet-date-button.open { border-color: #8b5cf6; box-shadow: 0 0 0 2px rgba(139,92,246,.12); }
                   .fleet-date-picker { position: absolute; top: calc(100% + 6px); left: 0; width: 264px; padding: 10px 12px 12px; box-sizing: border-box; background: #fff; border: 1px solid #b8c7dd; border-radius: 14px; box-shadow: 0 12px 28px rgba(15,23,42,.18); z-index: 1800; display: none; }
                   .fleet-date-picker.open { display: block; }
                   .fleet-calendar-header { display: grid; grid-template-columns: 32px 1fr 32px; gap: 8px; align-items: center; margin-bottom: 8px; }
                   .fleet-calendar-header button { height: 30px; border: 1px solid #cbd5e1; border-radius: 8px; background: #fff; color: #334155; cursor: pointer; font-size: 18px; line-height: 1; }
                   .fleet-calendar-month { height: 30px; border: 1px solid #b8c7dd; border-radius: 8px; display: flex; align-items: center; justify-content: center; color: #1e293b; font-size: 13px; font-weight: 600; }
                   .fleet-calendar-grid { display: grid; grid-template-columns: repeat(7, 1fr); gap: 2px; }
                   .fleet-calendar-weekday { height: 27px; display: flex; align-items: center; justify-content: center; color: #475569; font-size: 12px; font-weight: 600; }
                   .fleet-calendar-day { height: 30px; border: 0; border-radius: 8px; background: transparent; color: #1e293b; cursor: pointer; font: 13px Segoe UI,sans-serif; }
                   .fleet-calendar-day:hover { background: #f1f5f9; }
                   .fleet-calendar-day.outside { color: #94a3b8; }
                   .fleet-calendar-day.selected { border: 1.5px solid #a21caf; color: #86198f; font-weight: 700; background: #fdf4ff; }
                   .fleet-tracks-content .switch-row { gap: 8px; margin-bottom: 0; font-size: 13px; }
                   .fleet-tracks-content .switch-row input { width: 18px; height: 18px; }
                   .fleet-tracks-actions { display: flex; gap: 8px; margin-top: 10px; }
                   .fleet-tracks-actions button { flex: 1; border: 1px solid #cbd5e1; border-radius: 8px; padding: 8px; cursor: pointer; font: 600 12px Segoe UI,sans-serif; background: #fff; color: #0f172a; }
                   .fleet-tracks-actions button.primary { background: #0f766e; border-color: #0f766e; color: #fff; }
                   .fleet-track-legend { margin-top: 12px; padding: 9px 10px; border-radius: 8px; background: #f8fafc; font-size: 12px; color: #475569; line-height: 1.45; }
                   .fleet-track-status { margin-top: 10px; color: #475569; font-size: 12px; line-height: 1.4; }
                   .arrival-summary { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; padding: 10px 11px; border: 1px solid #dbe3ee; border-radius: 10px 10px 0 0; background: #f8fafc; }
                   .arrival-summary-title { margin-right: auto; color: #0f172a; font-size: 13px; font-weight: 700; }
                   .arrival-count { display: inline-flex; align-items: center; gap: 5px; padding: 3px 7px; border-radius: 999px; font-size: 11px; font-weight: 700; white-space: nowrap; }
                   .arrival-count.within { color: #166534; background: #dcfce7; }
                   .arrival-count.outside { color: #991b1b; background: #fee2e2; }
                   .arrival-count-dot { width: 7px; height: 7px; border-radius: 50%; background: currentColor; }
                   .arrival-table { width: 100%; border-collapse: separate; border-spacing: 0; table-layout: fixed; border: 1px solid #dbe3ee; border-top: 0; border-radius: 0 0 10px 10px; overflow: hidden; background: #fff; }
                   .arrival-table th { padding: 7px 8px; background: #f8fafc; border-bottom: 1px solid #dbe3ee; color: #64748b; font-size: 10px; font-weight: 700; letter-spacing: .03em; text-align: left; text-transform: uppercase; }
                   .arrival-table td { padding: 8px; border-bottom: 1px solid #edf2f7; color: #334155; vertical-align: middle; }
                   .arrival-table tr:last-child td { border-bottom: 0; }
                   .arrival-table .customer { width: 36%; color: #0f172a; font-weight: 600; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
                   .arrival-table .window { width: 20%; white-space: nowrap; }
                   .arrival-table .actual { width: 13%; color: #0f172a; font-weight: 700; white-space: nowrap; }
                   .arrival-table .result { width: 31%; }
                   .arrival-status { display: inline-flex; align-items: center; gap: 5px; font-weight: 700; white-space: nowrap; }
                   .arrival-status::before { content: ''; width: 8px; height: 8px; border-radius: 50%; background: #94a3b8; flex: 0 0 auto; }
                   .arrival-status.within { color: #15803d; }
                   .arrival-status.within::before { background: #22c55e; }
                   .arrival-status.outside { color: #b91c1c; }
                   .arrival-status.outside::before { background: #ef4444; }
                   .arrival-status.missing, .arrival-status.unknown { color: #64748b; }
                   .arrival-warning { margin-top: 8px; padding: 8px 10px; border: 1px solid #fde68a; border-radius: 8px; color: #854d0e; background: #fffbeb; }
                   .fleet-track-message { padding: 8px 10px; border-radius: 8px; background: #f1f5f9; border: 1px solid #e2e8f0; }
                   .fleet-track-swatch { display: inline-block; width: 18px; height: 4px; border-radius: 99px; background: #65a30d; vertical-align: middle; margin-right: 5px; }
                   .planned-track-swatch { background: #2563eb; }
                   .fleet-track-popup { min-width: 178px; padding: 7px 10px; font: 600 12px Segoe UI,sans-serif; color: #1e293b; line-height: 1.45; }
                   .fleet-track-popup strong { color: #0f172a; }
                   .map-options-header { display: flex; align-items: center; justify-content: space-between; padding: 16px 16px 10px; border-bottom: 1px solid #e2e8f0; }
                   .map-options-title { font-size: 25px; font-weight: 700; color: #0f172a; margin: 0; }
                   .map-options-close { border: 0; background: transparent; font-size: 24px; line-height: 1; cursor: pointer; color: #475569; padding: 2px; }
                   .map-options-content { padding: 12px 16px 16px; overflow: auto; }
                   .map-option-section { margin-top: 14px; }
                   .map-option-section h4 { margin: 0 0 10px; font-size: 12px; letter-spacing: .04em; text-transform: uppercase; color: #64748b; }
                   .style-grid { display: grid; grid-template-columns: 1fr 1fr; gap: 10px; }
                   .style-btn { border: 1px solid #d6deea; border-radius: 8px; background: #fff; padding: 10px 12px; cursor: pointer; text-align: left; min-height: 46px; }
                   .style-btn.active { border-color: #2563eb; box-shadow: 0 0 0 2px rgba(37,99,235,.14); }
                   .style-label { font-size: 16px; font-weight: 500; color: #0f172a; display: block; }
                   .switch-row { display: flex; align-items: center; gap: 10px; margin-bottom: 10px; font-size: 14px; color: #1e293b; }
                   .switch-row input { width: 20px; height: 20px; }
                   .range-row { display: grid; grid-template-columns: 1fr auto; align-items: center; gap: 12px; }
                   .range-row input[type=range] { width: 100%; accent-color: #800080; }
                   .range-value { min-width: 44px; text-align: right; font-size: 13px; font-weight: 700; color: #475569; }
                   .option-help { margin: 6px 0 0; font-size: 12px; color: #64748b; line-height: 1.35; }
                   .tour-hover-tooltip { position: absolute; z-index: 1400; pointer-events: none; transform: translate(-50%, calc(-100% - 10px)); background: rgba(15,23,42,.94); color: #f8fafc; border: 1px solid rgba(148,163,184,.45); border-radius: 8px; padding: 4px 8px; font-size: 12px; font-weight: 600; white-space: nowrap; box-shadow: 0 6px 16px rgba(2,6,23,.32); opacity: 0; transition: opacity .08s linear; }
                   .map-context-menu { position: absolute; z-index: 1700; display: none; min-width: 170px; padding: 5px; border: 1px solid #cbd5e1; border-radius: 10px; background: rgba(255,255,255,.98); box-shadow: 0 10px 28px rgba(15,23,42,.22); }
                   .map-context-menu.open { display: block; }
                   .map-context-menu button { width: 100%; padding: 9px 11px; border: 0; border-radius: 7px; background: transparent; color: #0f172a; cursor: pointer; text-align: left; font: 600 13px Segoe UI,sans-serif; }
                   .map-context-menu button:hover { background: #f1f5f9; }
                   .map-context-menu button:disabled { cursor: default; color: #800080; opacity: .78; background: #faf5ff; }
                   .tt-popup-content, .mapboxgl-popup-content { transform: scale(var(--gawela-pin-scale, 1)); transform-origin: center bottom; display: inline-block; padding: 0 !important; border-radius: 0 !important; background: transparent !important; box-shadow: none !important; }
                   .tt-popup-tip, .mapboxgl-popup-tip { display: none !important; }
                   .tt-popup, .tt-popup *, .mapboxgl-popup, .mapboxgl-popup * { pointer-events: none !important; user-select: none !important; -webkit-user-select: none !important; -webkit-user-drag: none !important; }
                   .tt-popup.gawela-order-popup .gawela-info-card, .tt-popup.gawela-order-popup .gawela-info-card *, .mapboxgl-popup.gawela-order-popup .gawela-info-card, .mapboxgl-popup.gawela-order-popup .gawela-info-card * { pointer-events: auto !important; }
                   .tt-popup .gawela-fleet-maps-link, .mapboxgl-popup .gawela-fleet-maps-link { pointer-events: auto !important; cursor: pointer; }
                   .tt-marker { pointer-events: auto !important; }
                   .tt-popup, .mapboxgl-popup { z-index: 1400 !important; }
                   .tt-popup.gawela-order-popup.gawela-popup-front, .mapboxgl-popup.gawela-order-popup.gawela-popup-front { z-index: 1500 !important; }
                   .tt-marker, .mapboxgl-marker { z-index: 1200 !important; }
                   .gawela-company-marker-layer,
                   .tt-marker.gawela-company-marker-layer,
                   .mapboxgl-marker.gawela-company-marker-layer { z-index: 1100 !important; }
                   .gawela-order-marker-layer,
                   .tt-marker.gawela-order-marker-layer,
                   .mapboxgl-marker.gawela-order-marker-layer { z-index: 1210 !important; }
                   .gawela-route-marker-layer,
                   .tt-marker.gawela-route-marker-layer,
                   .mapboxgl-marker.gawela-route-marker-layer { z-index: 1220 !important; }
                   .tour-hover-tooltip.visible { opacity: 1; }
                   .gawela-info-card { width: 420px; max-width: min(86vw, 420px); background: #ffffff; border: 1px solid #e6e8ee; border-radius: 14px; box-shadow: 0 8px 24px rgba(15, 23, 42, 0.15); color: #111827; overflow: hidden; }
                   .gawela-info-card-header { display: flex; align-items: flex-start; justify-content: space-between; gap: 12px; padding: 16px 18px 12px; }
                   .gawela-info-card-heading { min-width: 0; }
                   .gawela-info-card-actions { display: flex; align-items: center; gap: 8px; flex-shrink: 0; }
                   .gawela-info-card-close { width: 26px; height: 26px; padding: 0; border: 0; border-radius: 6px; background: transparent; color: #64748b; font: 20px/1 Segoe UI,sans-serif; cursor: pointer; }
                   .gawela-info-card-close:hover { background: #f1f5f9; color: #111827; }
                   .gawela-info-card-close:focus-visible { outline: 2px solid #7e22ce; outline-offset: 2px; }
                   .gawela-info-card-name { margin: 0; font-size: 18px; font-weight: 800; line-height: 1.12; letter-spacing: -0.01em; color: #111827; }
                   .gawela-info-card-delivery { display: table; margin: 7px 0 0; padding: 4px 7px; border-radius: 6px; font-size: 15px; line-height: 1.3; font-weight: 800; color: #1d4ed8; background: #eff6ff; }
                   .gawela-info-card-delivery-fixed { color: #b91c1c; background: #fef2f2; }
                   .gawela-info-card-delivery-confirmed { color: #15803d; background: #dcfce7; }
                   .gawela-info-card-delivery-provisional { color: #9a3412; background: #fff7ed; }
                   .gawela-info-card-delivery-period { margin: 6px 0 0; font-size: 15px; line-height: 1.3; font-weight: 700; color: #334155; }
                   .gawela-info-card-delivery-secondary { margin: 4px 0 0; font-size: 13px; line-height: 1.3; font-weight: 400; color: #64748b; }
                   .gawela-info-card-notes { margin: 6px 0 0; font-size: 15px; line-height: 1.28; font-weight: 700; color: #dc2626; white-space: pre-line; }
                   .gawela-info-card-badge { display: inline-block; font-size: 14px; line-height: 1; padding: 7px 10px; border-radius: 10px; background: #f3f4f6; color: #3f3f46; white-space: nowrap; }
                   .gawela-info-card-section { display: flex; align-items: flex-start; gap: 12px; padding: 12px 18px; border-top: 1px solid #eceef3; }
                   .gawela-info-card-section-weight { align-items: center; }
                   .gawela-info-card-icon-wrap { width: 48px; height: 48px; min-width: 48px; border-radius: 999px; background: #f4f6fb; display: flex; align-items: center; justify-content: center; }
                   .gawela-info-card-icon-wrap img { width: 28px; height: 28px; display: block; }
                   .gawela-info-card-line { margin: 0; font-size: 15px; line-height: 1.28; color: #1f2937; }
                   .gawela-info-card-label { margin: 0 0 4px; font-size: 15px; line-height: 1.24; font-weight: 700; color: #111827; }
                   .gawela-info-card-products-toggle { margin: 8px 0 0; padding: 0; border: 0; background: transparent; color: #7e22ce; cursor: pointer; font: 700 14px/1.25 Segoe UI, sans-serif; text-decoration: underline; }
                   .gawela-info-card-products-toggle:hover { color: #581c87; }
                   .gawela-info-card-weight { margin: 0; font-size: 19px; line-height: 1.2; color: #1f2937; }
                   .gawela-info-card-weight strong { font-weight: 800; color: #111827; }
                   .gawela-info-card-tail-wrap { height: 10px; display: flex; justify-content: center; margin-top: -1px; }
                   .gawela-info-card-tail { width: 18px; height: 10px; background: #ffffff; border-left: 1px solid #e6e8ee; border-right: 1px solid #e6e8ee; border-bottom: 1px solid #e6e8ee; clip-path: polygon(50% 100%, 0 0, 100% 0); box-sizing: border-box; }
                   .gawela-fleet-popup { min-width: 210px; max-width: min(78vw, 320px); background: #ffffff; border: 1px solid #e6e8ee; border-radius: 14px; box-shadow: 0 8px 24px rgba(15, 23, 42, 0.15); color: #111827; overflow: hidden; font: 14px/1.35 Segoe UI, sans-serif; }
                   .gawela-fleet-popup-header { padding: 12px 14px 8px; }
                   .gawela-fleet-popup-name { font-size: 15px; font-weight: 800; }
                   .gawela-fleet-popup-driver { margin-top: 2px; color: #475569; }
                   .gawela-fleet-popup-section { padding: 9px 14px; border-top: 1px solid #eceef3; color: #1f2937; }
                   .gawela-fleet-popup-line + .gawela-fleet-popup-line { margin-top: 3px; }
                   .gawela-fleet-popup-label { font-weight: 700; }
                   .gawela-fleet-popup-tail-wrap { height: 10px; display: flex; justify-content: center; margin-top: -1px; }
                   .gawela-fleet-popup-tail { width: 18px; height: 10px; background: #ffffff; border-left: 1px solid #e6e8ee; border-right: 1px solid #e6e8ee; border-bottom: 1px solid #e6e8ee; clip-path: polygon(50% 100%, 0 0, 100% 0); box-sizing: border-box; }
                 </style>
               </head>
               <body>
                 <div id="map"></div>
                 <div id="status" class="status">Karte wird initialisiert...</div>
                 <div id="tourHoverTooltip" class="tour-hover-tooltip" aria-hidden="true"></div>
                 <div id="mapContextMenu" class="map-context-menu" aria-hidden="true">
                   <button id="addManualStopButton" type="button">Stopp hinzufügen</button>
                   <button id="addPinToTourButton" type="button" hidden>Zu Tour hinzufügen</button>
                   <button id="manuallyPlacePinButton" type="button" hidden>Pin manuell setzen</button>
                   <button id="newXmlSeenButton" type="button" hidden>Als gesehen markieren</button>
                 </div>
                 <div class="map-zoom-controls" aria-label="Kartensteuerung">
                   <button id="mapZoomIn" class="map-zoom-button" type="button" aria-label="Karte vergrössern" title="Vergrössern">+</button>
                   <button id="mapZoomOut" class="map-zoom-button" type="button" aria-label="Karte verkleinern" title="Verkleinern">−</button>
                   <button id="mapNorth" class="map-zoom-button map-north-button" type="button" aria-label="Karte nach Norden ausrichten" title="Nach Norden ausrichten">↑N</button>
                 </div>
                 <div class="map-style-switch" aria-label="Kartendarstellung">
                   <button class="map-style-switch-button" type="button" data-quick-map-style="standard">Karte</button>
                   <button class="map-style-switch-button" type="button" data-quick-map-style="satellite">Satellit</button>
                 </div>
                 <div class="map-top-controls">
                   <div id="speedLimitBadge" class="speed-limit-badge __SPEED_LIMIT_BADGE_HIDDEN__" aria-label="Aktuell berücksichtigte Höchstgeschwindigkeit">
                     <span>__CURRENT_ROUTE_MAX_SPEED__</span>
                   </div>
                   <button id="mapOptionsToggle" class="map-options-toggle" type="button" aria-label="Map options">__MAP_OPTIONS_BUTTON_CONTENT__</button>
                   <button id="fleetTracksToggle" class="fleet-tracks-toggle" type="button" aria-label="Positionsverlauf anzeigen" title="Positionsverlauf">__FLEET_TRACKS_BUTTON_CONTENT__</button>
                   <button id="detailsToggle" class="details-toggle" type="button" aria-label="Auftragsdetails umschalten">&#xE76B;</button>
                 </div>
                 <aside id="fleetTracksOverlay" class="fleet-tracks-overlay" aria-hidden="true">
                   <div class="map-options-header"><h3 class="map-options-title">Fahrzeugverlauf</h3><button id="fleetTracksClose" class="map-options-close" type="button" aria-label="Schliessen">&times;</button></div>
                   <div class="fleet-tracks-content">
                     <div class="map-option-section"><h4>Mitarbeiter</h4><select id="fleetTrackVehicle" disabled></select></div>
                     <div class="map-option-section"><h4>Tag</h4><div class="fleet-date-picker-wrap"><button id="fleetTrackDate" class="fleet-date-button" type="button"><span></span><span>&#x1F4C5;</span></button><div id="fleetTrackDatePicker" class="fleet-date-picker"></div></div></div>
                     <div class="fleet-tracks-actions"><button id="fleetTrackClear" type="button">Ausblenden</button><button id="fleetTrackLoad" class="primary" type="button">Verlauf laden</button></div>
                     <div id="fleetTrackStatus" class="fleet-track-status" role="status" hidden></div>
                     <div id="fleetTrackProbeWarning" class="fleet-track-status" role="status" hidden>Der Fahrverlauf konnte nicht für alle Fahrzeuge geprüft werden.</div>
                   </div>
                 </aside>
                 <aside id="mapOptionsOverlay" class="map-options-overlay" aria-hidden="true">
                   <div class="map-options-header">
                     <h3 class="map-options-title">Map options</h3>
                     <button id="mapOptionsClose" class="map-options-close" type="button" aria-label="Close">&times;</button>
                   </div>
                   <div class="map-options-content">
                     <div class="map-option-section">
                       <h4>Map styles</h4>
                       <div class="style-grid">
                         <button type="button" class="style-btn" data-style="standard"><span class="style-label">Standard</span></button>
                         <button type="button" class="style-btn" data-style="light"><span class="style-label">Light</span></button>
                         <button type="button" class="style-btn" data-style="dark"><span class="style-label">Dark</span></button>
                         <button type="button" class="style-btn" data-style="satellite"><span class="style-label">Satellite</span></button>
                       </div>
                     </div>
                     <div class="map-option-section">
                       <h4>Infokarten</h4>
                       <div class="range-row">
                         <input type="range" id="pinInfoCardScale" min="0.7" max="1.8" step="0.01" />
                         <span id="pinInfoCardScaleValue" class="range-value">100%</span>
                       </div>
                       <p class="option-help">Doppelklick auf den Regler setzt die Standardgröße zurück.</p>
                     </div>
                     <div class="map-option-section">
                       <h4>Traffic</h4>
                       <label class="switch-row"><input type="checkbox" id="toggleTrafficIncidents" /> Traffic incidents</label>
                       <label class="switch-row"><input type="checkbox" id="toggleTrafficFlow" /> Traffic flow</label>
                     </div>
                     <div class="map-option-section">
                       <h4>Labels</h4>
                       <label class="switch-row"><input type="checkbox" id="toggleRoadLabels" checked /> Strassen / Ortsnamen</label>
                       <label class="switch-row"><input type="checkbox" id="togglePoi" checked /> POIs</label>
                     </div>
                     <div class="map-option-section">
                       <h4>Routing</h4>
                       <label class="switch-row"><input type="checkbox" id="toggleVehicleDimensions" /> Fahrzeugmasse beruecksichtigen</label>
                       <label class="switch-row"><input type="checkbox" id="toggleVehicleWeightRestrictions" /> Gewichtsrestriktionen beruecksichtigen</label>
                       <label class="switch-row"><input type="checkbox" id="toggleDepartAtTraffic" /> Traffic zur Startzeit verwenden</label>
                       <label class="switch-row"><input type="checkbox" id="toggleAvoidFerries" /> Fähre vermeiden</label>
                     </div>
                   </div>
                 </aside>
                 <script>
                   const apiKey = '__TT_KEY__';
                   const initialOverlayStyle = '__TT_OVERLAY_STYLE__';
                   const showTraffic = __TT_TRAFFIC__;
                   const showTrafficIncidents = __TT_TRAFFIC_INCIDENTS__;
                   const showRoadLabels = __TT_ROAD_LABELS__;
                   const showPoi = __TT_POI__;
                   const useVehicleDimensions = __TT_USE_VEHICLE_DIMENSIONS__;
                   const useVehicleWeightRestrictions = __TT_USE_VEHICLE_WEIGHT_RESTRICTIONS__;
                   const useDepartAtTraffic = __TT_USE_DEPART_AT_TRAFFIC__;
                   const avoidFerries = __TT_AVOID_FERRIES__;
                   const initialPinInfoCardScale = __PIN_INFO_CARD_SCALE__;
                   const useTileCache = __TT_TILE_CACHE__;
                   window.gawelaMapReady = false;
                   const tourHoverTooltipEl = document.getElementById('tourHoverTooltip');
                   const mapContextMenuEl = document.getElementById('mapContextMenu');
                   const addManualStopButtonEl = document.getElementById('addManualStopButton');
                   const addPinToTourButtonEl = document.getElementById('addPinToTourButton');
                   const manuallyPlacePinButtonEl = document.getElementById('manuallyPlacePinButton');
                   const newXmlSeenButtonEl = document.getElementById('newXmlSeenButton');
                   const detailsToggleEl = document.getElementById('detailsToggle');
                   const fleetTracksToggleEl = document.getElementById('fleetTracksToggle');
                   const fleetTracksOverlayEl = document.getElementById('fleetTracksOverlay');
                   const fleetTracksCloseEl = document.getElementById('fleetTracksClose');
                   const fleetTrackVehicleEl = document.getElementById('fleetTrackVehicle');
                   const fleetTrackDateEl = document.getElementById('fleetTrackDate');
                   const fleetTrackDatePickerEl = document.getElementById('fleetTrackDatePicker');
                   const fleetTrackLoadEl = document.getElementById('fleetTrackLoad');
                   const fleetTrackClearEl = document.getElementById('fleetTrackClear');
                   const fleetTrackStatusEl = document.getElementById('fleetTrackStatus');
                   let fleetTrackSelectedDate = new Date();
                   let fleetTrackProbeId = 0;
                   let fleetTrackProbedDate = '';
                   let fleetTrackCalendarMonth = new Date(fleetTrackSelectedDate.getFullYear(), fleetTrackSelectedDate.getMonth(), 1);
                   const pad2 = value => String(value).padStart(2, '0');
                   const formatFleetTrackDate = value => `${pad2(value.getDate())}.${pad2(value.getMonth() + 1)}.${value.getFullYear()}`;
                   const toFleetTrackIsoDate = value => `${value.getFullYear()}-${pad2(value.getMonth() + 1)}-${pad2(value.getDate())}`;
                   const renderFleetTrackOptions = (options, emptyMessage, selected = '') => {
                     if (!fleetTrackVehicleEl) return;
                     fleetTrackVehicleEl.replaceChildren(...(options.length
                       ? options.map(option => new Option(option.name, option.uid))
                       : [new Option(emptyMessage, '')]));
                     fleetTrackVehicleEl.value = options.find(option => option.uid === selected)?.uid ?? options[0]?.uid ?? '';
                     fleetTrackVehicleEl.disabled = options.length === 0;
                     if (fleetTrackLoadEl) fleetTrackLoadEl.disabled = options.length === 0;
                   };
                   const fleetTrackProbeWarning = document.getElementById('fleetTrackProbeWarning');
                   const requestFleetTrackProbe = () => {
                     const date = toFleetTrackIsoDate(fleetTrackSelectedDate);
                     const selected = date === fleetTrackProbedDate ? fleetTrackVehicleEl?.value || '' : '';
                     fleetTrackProbedDate = date;
                     if (fleetTrackProbeWarning) fleetTrackProbeWarning.hidden = true;
                     const id = ++fleetTrackProbeId;
                     renderFleetTrackOptions([], 'Fahrverlauf wird geprüft …');
                     window.gawelaSetFleetTrackProbe = result => {
                       if (!result || result.id !== fleetTrackProbeId || result.id !== id) return;
                       const options = result.options || [];
                       renderFleetTrackOptions(options, result.failed ? 'Fahrverlauf konnte nicht geprüft werden' : 'Kein Fahrverlauf an diesem Tag', selected);
                       if (fleetTrackProbeWarning) fleetTrackProbeWarning.hidden = !(result.failed && options.length);
                     };
                     window.chrome.webview.postMessage(`webfleetTrackProbe:${date}|${id}`);
                   };
                   const requestFleetTrackLoad = () => {
                     if (!fleetTrackVehicleEl || !fleetTrackVehicleEl.value) return;
                     window.chrome.webview.postMessage(`webfleetTrack:${fleetTrackVehicleEl.value}|${toFleetTrackIsoDate(fleetTrackSelectedDate)}`);
                   };
                   const renderFleetTrackCalendar = () => {
                     if (!fleetTrackDatePickerEl || !fleetTrackDateEl) return;
                     const year = fleetTrackCalendarMonth.getFullYear(); const month = fleetTrackCalendarMonth.getMonth();
                     const first = new Date(year, month, 1); const offset = (first.getDay() + 6) % 7;
                     const gridStart = new Date(year, month, 1 - offset);
                     const monthLabel = new Intl.DateTimeFormat('de-CH', { month: 'long', year: 'numeric' }).format(first);
                     let days = ['M','D','M','D','F','S','S'].map(day => `<div class='fleet-calendar-weekday'>${day}</div>`).join('');
                     for (let i = 0; i < 42; i++) { const day = new Date(gridStart.getFullYear(), gridStart.getMonth(), gridStart.getDate() + i); const isSelected = toFleetTrackIsoDate(day) === toFleetTrackIsoDate(fleetTrackSelectedDate); days += `<button type='button' class='fleet-calendar-day${day.getMonth() !== month ? ' outside' : ''}${isSelected ? ' selected' : ''}' data-fleet-date='${toFleetTrackIsoDate(day)}'>${day.getDate()}</button>`; }
                     fleetTrackDatePickerEl.innerHTML = `<div class='fleet-calendar-header'><button type='button' data-fleet-month='-1'>&#x2039;</button><div class='fleet-calendar-month'>${monthLabel}</div><button type='button' data-fleet-month='1'>&#x203A;</button></div><div class='fleet-calendar-grid'>${days}</div>`;
                     fleetTrackDateEl.querySelector('span').textContent = formatFleetTrackDate(fleetTrackSelectedDate);
                     fleetTrackDatePickerEl.querySelectorAll('[data-fleet-month]').forEach(button => button.addEventListener('click', () => { fleetTrackCalendarMonth = new Date(year, month + Number(button.dataset.fleetMonth), 1); renderFleetTrackCalendar(); }));
                     fleetTrackDatePickerEl.querySelectorAll('[data-fleet-date]').forEach(button => button.addEventListener('click', () => { const [selectedYear, selectedMonth, selectedDay] = button.dataset.fleetDate.split('-').map(Number); fleetTrackSelectedDate = new Date(selectedYear, selectedMonth - 1, selectedDay); fleetTrackCalendarMonth = new Date(selectedYear, selectedMonth - 1, 1); fleetTrackDatePickerEl.classList.remove('open'); fleetTrackDateEl.classList.remove('open'); renderFleetTrackCalendar(); requestFleetTrackProbe(); }));
                   };
                   // A child of the scrollable content is clipped regardless of its z-index.
                   // Render the calendar at document level and anchor it to the date field.
                   if (fleetTrackDatePickerEl) document.body.appendChild(fleetTrackDatePickerEl);
                   const closeFleetTrackCalendar = () => {
                     if (fleetTrackDatePickerEl) fleetTrackDatePickerEl.classList.remove('open');
                     if (fleetTrackDateEl) fleetTrackDateEl.classList.remove('open');
                   };
                   const positionFleetTrackCalendar = () => {
                     if (!fleetTrackDatePickerEl || !fleetTrackDateEl || !fleetTrackDatePickerEl.classList.contains('open')) return;
                     const rect = fleetTrackDateEl.getBoundingClientRect();
                     const width = Math.min(264, Math.max(0, window.innerWidth - 16));
                     fleetTrackDatePickerEl.style.position = 'fixed';
                     fleetTrackDatePickerEl.style.width = `${width}px`;
                     fleetTrackDatePickerEl.style.left = `${Math.max(8, Math.min(rect.left, window.innerWidth - width - 8))}px`;
                     const height = fleetTrackDatePickerEl.offsetHeight;
                     const below = rect.bottom + 6;
                     const top = below + height <= window.innerHeight - 8 ? below : Math.max(8, rect.top - height - 6);
                     fleetTrackDatePickerEl.style.top = `${top}px`;
                     fleetTrackDatePickerEl.style.maxHeight = `${Math.max(0, window.innerHeight - top - 8)}px`;
                     fleetTrackDatePickerEl.style.overflowY = 'auto';
                   };
                   renderFleetTrackCalendar();
                   if (fleetTrackDateEl) fleetTrackDateEl.addEventListener('click', () => { fleetTrackDatePickerEl.classList.toggle('open'); fleetTrackDateEl.classList.toggle('open'); positionFleetTrackCalendar(); });
                   window.addEventListener('resize', positionFleetTrackCalendar);
                   if (fleetTracksOverlayEl) fleetTracksOverlayEl.addEventListener('scroll', positionFleetTrackCalendar, true);
                   document.addEventListener('keydown', evt => { if (evt.key === 'Escape') closeFleetTrackCalendar(); });
                   document.addEventListener('pointerdown', evt => {
                     if (fleetTrackDatePickerEl && fleetTrackDateEl && !fleetTrackDatePickerEl.contains(evt.target) && !fleetTrackDateEl.contains(evt.target)) closeFleetTrackCalendar();
                   });
                   const setFleetTracksOverlayOpen = (open) => { if (!fleetTracksOverlayEl) return; if (!open) closeFleetTrackCalendar(); fleetTracksOverlayEl.classList.toggle('open', open); fleetTracksOverlayEl.setAttribute('aria-hidden', open ? 'false' : 'true'); if (open) requestFleetTrackProbe(); };
                   if (fleetTracksToggleEl) fleetTracksToggleEl.addEventListener('click', () => setFleetTracksOverlayOpen(!fleetTracksOverlayEl.classList.contains('open')));
                   if (fleetTracksCloseEl) fleetTracksCloseEl.addEventListener('click', () => setFleetTracksOverlayOpen(false));
                   if (fleetTrackLoadEl) fleetTrackLoadEl.addEventListener('click', requestFleetTrackLoad);
                   if (fleetTrackClearEl) fleetTrackClearEl.addEventListener('click', () => { window.chrome.webview.postMessage('webfleetTrack:clear'); });

                   const statusEl = document.getElementById('status');
                   let generalStatusText = '';
                   let generalStatusIsError = false;
                   let trafficStatusText = '';
                   const renderMapStatus = () => {
                     if (!statusEl) return;
                     statusEl.textContent = generalStatusIsError ? generalStatusText : (trafficStatusText || generalStatusText);
                     statusEl.classList.toggle('visible', generalStatusIsError || !!trafficStatusText);
                   };
                   const setStatus = (t, isError = false) => {
                     generalStatusText = t;
                     generalStatusIsError = !!isError;
                     renderMapStatus();
                   };
                   const setTrafficStatus = text => {
                     trafficStatusText = text;
                     renderMapStatus();
                   };
                   const postDiag = (ok, reason) => {
                     if (window.chrome && window.chrome.webview) {
                       window.chrome.webview.postMessage(`mapdiag:${ok ? 'ok' : 'error'}:${reason || ''}`);
                     }
                   };

                   window.gawelaSetMarkers = function() {};
                   window.gawelaSetFleetVehicles = function() {};
                   window.gawelaSetFleetTrackAvailability = function() {};
                   window.gawelaSetFleetTrack = function() {};
                   window.gawelaSetFleetTrackStatus = function() {};
                   window.gawelaSetRoute = function() {};
                   window.gawelaSetCompanyMarker = function() {};
                   window.gawelaSetPlannedTourOverlays = function() {};
                   window.gawelaHighlightPlannedTourOverlay = function() {};
                   window.gawelaFocusPlannedTourOverlay = function() {};
                   window.gawelaHighlightMarker = function() {};
                   window.gawelaHighlightRouteStop = function() {};
                   window.gawelaSetRouteInfo = function() {};
                   window.gawelaSetAllMarkerPopupsVisible = function() {};
                   window.gawelaSetStickyPopupOrderId = function() {};
                   window.gawelaSetPopupSizeMultiplier = function() {};
                   window.gawelaSetPopupZoomBehaviorStrength = function() {};
                   window.gawelaSetTempSearchMarker = function() {};
                   window.gawelaClearTempSearchMarker = function() {};
                   const resolveDetailsToggleGlyph = (glyph) => {
                     const value = (glyph || '').toString().trim();
                     if (value === '>') return '\uE76C';
                     if (value === '<') return '\uE76B';
                     return '\uE76B';
                   };
                   window.gawelaSetDetailsToggle = function(isVisible, glyph) {
                     if (!detailsToggleEl) return;
                     const visible = !!isVisible;
                     detailsToggleEl.classList.toggle('visible', visible);
                     detailsToggleEl.setAttribute('aria-hidden', visible ? 'false' : 'true');
                     detailsToggleEl.textContent = resolveDetailsToggleGlyph(glyph);
                   };
                   if (detailsToggleEl) {
                     detailsToggleEl.addEventListener('click', () => {
                       if (window.chrome && window.chrome.webview) {
                         window.chrome.webview.postMessage('toggleDetails');
                       }
                     });
                   }
                   window.gawelaAddToRoute = function() {};

                   if (!apiKey || !apiKey.trim()) {
                     setStatus('TomTom API-Key fehlt.', true);
                     postDiag(false, 'TomTom API-Key fehlt.');
                   } else {
                     const loadCss = (href) => new Promise((resolve, reject) => {
                       const l = document.createElement('link');
                       l.rel = 'stylesheet';
                       l.href = href;
                       l.onload = () => resolve();
                       l.onerror = () => reject(new Error(`CSS konnte nicht geladen werden: ${href}`));
                       document.head.appendChild(l);
                     });

                     const loadScript = (src) => new Promise((resolve, reject) => {
                       const s = document.createElement('script');
                       s.src = src;
                       s.async = false;
                       s.onload = () => resolve();
                       s.onerror = () => reject(new Error(`Script konnte nicht geladen werden: ${src}`));
                       document.head.appendChild(s);
                     });

                     const tomTomCssCandidates = [
                       'https://api.tomtom.com/maps-sdk-for-web/cdn/5.x/5.64.0/maps/maps.css',
                       'https://api.tomtom.com/maps-sdk-for-web/cdn/5.x/5.51.0/maps/maps.css'
                     ];

                     const tomTomJsCandidates = [
                       'https://api.tomtom.com/maps-sdk-for-web/cdn/5.x/5.64.0/maps/maps-web.min.js',
                       'https://api.tomtom.com/maps-sdk-for-web/cdn/5.x/5.51.0/maps/maps-web.min.js'
                     ];

                     const tryLoadFromCandidates = async (candidates, loader) => {
                       let lastError = null;
                       for (const candidate of candidates) {
                         try {
                           await loader(candidate);
                           return candidate;
                         } catch (err) {
                           lastError = err;
                         }
                       }

                       throw lastError || new Error('Keine Quelle erfolgreich geladen.');
                     };

                     (async function init() {
                       try {
                         const loadedCss = await tryLoadFromCandidates(tomTomCssCandidates, loadCss);
                         const loadedJs = await tryLoadFromCandidates(tomTomJsCandidates, loadScript);

                         if (!(window.tt && typeof window.tt.map === 'function')) {
                           throw new Error('TomTom Maps SDK konnte nicht geladen werden.');
                         }

                         const ttSdk = window.tt;
                         const preferredTileSize = (window.devicePixelRatio || 1) > 1 ? 512 : 256;
                         const mapState = {
                           style: ['standard', 'light', 'dark', 'satellite'].includes((initialOverlayStyle || '').toLowerCase())
                             ? (initialOverlayStyle || '').toLowerCase()
                             : 'standard',
                           trafficFlow: !!showTraffic,
                           trafficIncidents: !!showTrafficIncidents,
                           showRoadLabels: !!showRoadLabels,
                           showPoi: !!showPoi,
                           useVehicleDimensions: !!useVehicleDimensions,
                           useVehicleWeightRestrictions: !!useVehicleWeightRestrictions,
                           useDepartAtTraffic: !!useDepartAtTraffic,
                           avoidFerries: !!avoidFerries
                         };
                         const postMapOptions = () => {
                           if (!(window.chrome && window.chrome.webview)) return;
                           const trafficFlowToken = mapState.trafficFlow ? '1' : '0';
                           const trafficIncidentsToken = mapState.trafficIncidents ? '1' : '0';
                           const showRoadLabelsToken = mapState.showRoadLabels ? '1' : '0';
                           const showPoiToken = mapState.showPoi ? '1' : '0';
                           const useVehicleDimensionsToken = mapState.useVehicleDimensions ? '1' : '0';
                           const useVehicleWeightRestrictionsToken = mapState.useVehicleWeightRestrictions ? '1' : '0';
                           const useDepartAtTrafficToken = mapState.useDepartAtTraffic ? '1' : '0';
                           const avoidFerriesToken = mapState.avoidFerries ? '1' : '0';
                           window.chrome.webview.postMessage(`mapopts:${mapState.style}|${trafficFlowToken}|${trafficIncidentsToken}|${showRoadLabelsToken}|${showPoiToken}|${useVehicleDimensionsToken}|${useVehicleWeightRestrictionsToken}|${useDepartAtTrafficToken}|${avoidFerriesToken}`);
                         };
                         const cacheSuffix = useTileCache ? '' : `&nocache=${Date.now()}`;

                         const applyStyleThumbPreviews = () => {};

                        const resolveVectorStyleUri = (styleKey) => {
                          const normalized = (styleKey || '').toLowerCase();
                          if (normalized === 'dark') return 'tomtom://vector/1/basic-night';
                          if (normalized === 'light') return 'tomtom://vector/1/basic-light';
                          return 'tomtom://vector/1/basic-main';
                        };

                        const resolveSatelliteStyleUrl = () => {
                          return `https://api.tomtom.com/style/1/style/*?map=2/basic_street-satellite&poi=2/poi_satellite&key=${encodeURIComponent(apiKey)}${cacheSuffix}`;
                        };

                        const resolveInitialStyleUri = () => {
                          const normalized = (mapState.style || '').toLowerCase();
                          if (normalized === 'satellite') {
                            return resolveSatelliteStyleUrl();
                          }

                          return resolveVectorStyleUri(normalized);
                        };
                        // Limit navigation to Switzerland + nearby border region to avoid unnecessary world-wide tile/API traffic.
                        const mapMaxBounds = [
                          [5.2, 45.4],   // [westLng, southLat]
                          [11.2, 48.3]   // [eastLng, northLat]
                        ];

                         const viewport = __INITIAL_MAP_VIEWPORT__;
                         const map = ttSdk.map({
                           key: apiKey,
                           container: 'map',
                           attributionControlPosition: 'bottom-left',
                           style: resolveInitialStyleUri(),
                           center: viewport ? [viewport.Longitude, viewport.Latitude] : [8.5417, 47.3769],
                           zoom: viewport ? viewport.Zoom : 10,
                           bearing: viewport ? viewport.Bearing : 0,
                           pitch: viewport ? viewport.Pitch : 0,
                           minZoom: 6.5,
                           maxBounds: mapMaxBounds
                         });
                         window.gawelaGetViewport = function() {
                           const center = map.getCenter();
                           return { Longitude: center.lng, Latitude: center.lat, Zoom: map.getZoom(),
                             Bearing: map.getBearing(), Pitch: map.getPitch() };
                         };
                         const mapCanvas = map.getCanvas();
                         let manualStopContextCoordinates = null;
                         let contextMenuOrderId = '';
                         let contextMenuIsSearchPin = false;
                         const closeMapContextMenu = () => {
                           manualStopContextCoordinates = null;
                           contextMenuOrderId = '';
                           contextMenuIsSearchPin = false;
                           if (!mapContextMenuEl) return;
                           mapContextMenuEl.classList.remove('open');
                           mapContextMenuEl.setAttribute('aria-hidden', 'true');
                         };
                         mapCanvas.addEventListener('contextmenu', event => event.preventDefault());
                         const openMapContextMenu = (point, coordinates, orderId = '', isLocationManuallySet = false, isSearchPin = false, isNewXmlImport = false) => {
                           if (!mapContextMenuEl) return;
                           contextMenuOrderId = (orderId || '').toString().trim();
                           contextMenuIsSearchPin = isSearchPin === true;
                           manualStopContextCoordinates = coordinates;
                           const isExistingPin = contextMenuOrderId.length > 0;
                           const isInteractivePin = isExistingPin || contextMenuIsSearchPin;
                           if (addManualStopButtonEl) addManualStopButtonEl.hidden = isInteractivePin;
                           if (addPinToTourButtonEl) addPinToTourButtonEl.hidden = !isInteractivePin;
                           if (manuallyPlacePinButtonEl) manuallyPlacePinButtonEl.hidden = !isExistingPin;
                           if (newXmlSeenButtonEl) newXmlSeenButtonEl.hidden = !isExistingPin || !isNewXmlImport;
                           if (manuallyPlacePinButtonEl && isExistingPin) {
                             manuallyPlacePinButtonEl.textContent = isLocationManuallySet
                               ? 'Pin manuell setzen (manuell gesetzt)'
                               : 'Pin manuell setzen';
                           }
                           mapContextMenuEl.style.left = `${Math.max(8, Math.min(point.x, mapCanvas.clientWidth - 190))}px`;
                           const menuHeight = isExistingPin ? (isNewXmlImport ? 130 : 92) : 55;
                           mapContextMenuEl.style.top = `${Math.max(8, Math.min(point.y, mapCanvas.clientHeight - menuHeight))}px`;
                           mapContextMenuEl.classList.add('open');
                           mapContextMenuEl.setAttribute('aria-hidden', 'false');
                         };
                         map.on('contextmenu', evt => {
                           if (!evt || !evt.lngLat || !mapContextMenuEl) return;
                           const point = evt.point || map.project(evt.lngLat);
                           openMapContextMenu(point, { lat: Number(evt.lngLat.lat), lon: Number(evt.lngLat.lng) });
                         });
                         map.on('click', closeMapContextMenu);
                         map.on('dragstart', closeMapContextMenu);
                         if (addManualStopButtonEl) {
                           addManualStopButtonEl.addEventListener('click', event => {
                             event.stopPropagation();
                             const coordinates = manualStopContextCoordinates;
                             closeMapContextMenu();
                             if (!coordinates || !Number.isFinite(coordinates.lat) || !Number.isFinite(coordinates.lon)) return;
                             if (window.chrome && window.chrome.webview) {
                               window.chrome.webview.postMessage(`addManualStop:${coordinates.lat.toFixed(6)}:${coordinates.lon.toFixed(6)}`);
                             }
                           });
                         }
                         if (addPinToTourButtonEl) {
                           addPinToTourButtonEl.addEventListener('click', event => {
                             event.stopPropagation();
                             const orderId = contextMenuOrderId;
                             const coordinates = manualStopContextCoordinates;
                             const isSearchPin = contextMenuIsSearchPin;
                             closeMapContextMenu();
                             if (orderId && window.chrome && window.chrome.webview) {
                               window.chrome.webview.postMessage(`add:${orderId}`);
                             } else if (isSearchPin && coordinates && window.chrome && window.chrome.webview) {
                               window.chrome.webview.postMessage(`addManualStop:${coordinates.lat.toFixed(6)}:${coordinates.lon.toFixed(6)}`);
                             }
                           });
                         }
                         if (manuallyPlacePinButtonEl) {
                           manuallyPlacePinButtonEl.addEventListener('click', event => {
                             event.stopPropagation();
                             const orderId = contextMenuOrderId;
                             closeMapContextMenu();
                             if (orderId && window.chrome && window.chrome.webview) {
                               window.chrome.webview.postMessage(`manuallyPlacePin:${orderId}`);
                             }
                           });
                         }
                         if (newXmlSeenButtonEl) newXmlSeenButtonEl.addEventListener('click', event => {
                           event.stopPropagation();
                           const orderId = contextMenuOrderId;
                           closeMapContextMenu();
                           if (orderId && window.chrome && window.chrome.webview) window.chrome.webview.postMessage(`newXmlSeen:${orderId}`);
                         });
                         const mapZoomInEl = document.getElementById('mapZoomIn');
                         const mapZoomOutEl = document.getElementById('mapZoomOut');
                         const changeMapZoom = (delta, around = null) => {
                           const currentZoom = Number(map.getZoom());
                           if (!Number.isFinite(currentZoom)) return;
                           const minZoom = typeof map.getMinZoom === 'function' ? Number(map.getMinZoom()) : 6.5;
                           const maxZoom = typeof map.getMaxZoom === 'function' ? Number(map.getMaxZoom()) : 22;
                           const nextZoom = Math.max(Number.isFinite(minZoom) ? minZoom : 6.5, Math.min(Number.isFinite(maxZoom) ? maxZoom : 22, currentZoom + delta));
                           if (typeof map.easeTo === 'function') {
                             const options = { zoom: nextZoom, duration: 220 };
                             if (around) options.around = around;
                             map.easeTo(options);
                           } else if (typeof map.setZoom === 'function') {
                             map.setZoom(nextZoom);
                           }
                         };
                         if (mapZoomInEl) mapZoomInEl.addEventListener('click', () => changeMapZoom(1));
                         if (mapZoomOutEl) mapZoomOutEl.addEventListener('click', () => changeMapZoom(-1));
                         const mapNorthEl = document.getElementById('mapNorth');
                         if (mapNorthEl) mapNorthEl.addEventListener('click', () => {
                           map.easeTo({ bearing: 0, duration: 300 });
                         });
                         mapCanvas.style.cursor = 'grab';
                         mapCanvas.addEventListener('mousedown', () => { mapCanvas.style.cursor = 'grabbing'; });
                         mapCanvas.addEventListener('mouseup', () => { mapCanvas.style.cursor = 'grab'; });
                         mapCanvas.addEventListener('mouseleave', () => { mapCanvas.style.cursor = 'grab'; });

                         let markerMap = new Map();
                         let routeMarkerMap = new Map();
                         let mapMarkers = [];
                         let fleetMarkers = [];
                         let companyMarkers = [];
                         let routeMarkers = [];
                         let plannedTourManualStopMarkers = [];
                         let tempSearchMarker = null;
                         let companyMarkerLocation = null;
                         let hasAppliedInitialMarkerFit = viewport !== null;
                         let routePopupVisible = false;
                         let markerPopupHoverEnabled = true;
                         let stickyPopupOrderId = '';
                         const dismissedOrderPopupIds = new Set();
                         let activeOrderPopupElement = null;
                         let routeStopHitTargets = [];
                         let routeStopCanvasClickBound = false;
                         let lastAutoCenteredRouteKey = '';
                         let markerScale = 1.0;
                         let manualPopupScale = 1.0;
                         let zoomPopupScale = 1.0;
                         let popupZoomBehaviorStrength = 1.0;
                         let zoomScaleRafScheduled = false;
                         let markerFanOutRafScheduled = false;
                         let hoveredOverlapGroupKey = '';
                         let overlapHoverResetHandle = 0;
                         const openMarkerPopupOnHover = marker => {
                           if (!markerPopupHoverEnabled) return;
                           if (!marker || typeof marker.getPopup !== 'function') return;
                           const popup = marker.getPopup();
                           if (!popup) return;
                           dismissedOrderPopupIds.delete(String(marker.__gawelaOrderId || ''));
                           if (typeof popup.isOpen !== 'function' || !popup.isOpen()) popup.addTo(map);
                           scalePopupElement(popup);
                           enableOrderPopupInteraction(popup);
                           bringOrderPopupToFront(popup);
                         };
                         const closeMarkerPopupAfterHover = marker => {
                           if (!marker || routePopupVisible || typeof marker.getPopup !== 'function') return;
                           const markerId = marker.__gawelaOrderId ? String(marker.__gawelaOrderId) : '';
                           if (stickyPopupOrderId && markerId === stickyPopupOrderId) return;
                           const popup = marker.getPopup();
                           if (popup) popup.remove();
                         };
                         const applyScaleVariable = (scale) => {
                           const value = Number.isFinite(scale) ? Math.max(0.35, Math.min(2.4, scale)) : 1.0;
                           markerScale = value;
                           document.documentElement.style.setProperty('--gawela-pin-scale', String(value));
                           scheduleMarkerFanOutRecompute();
                         };
                         const getZoomBasedInfoCardScale = (zoom) => {
                           const strength = Number.isFinite(popupZoomBehaviorStrength)
                             ? Math.max(0.2, Math.min(4.0, popupZoomBehaviorStrength))
                             : 1.0;
                           const minZoom = 5.5;
                           const maxZoom = 15.0;
                           const minScale = Math.max(0.05, 0.40 - (0.09 * strength));
                           const maxScale = 1.0;
                           const normalizedRaw = (Number(zoom) - minZoom) / (maxZoom - minZoom);
                           const normalized = Math.max(0, Math.min(1, normalizedRaw));
                           const exponent = 0.55 + (0.85 * strength);
                           const eased = Math.pow(normalized, exponent);
                           return minScale + (eased * (maxScale - minScale));
                         };
                         const recomputePopupScale = () => {
                           const currentZoom = (map && typeof map.getZoom === 'function') ? map.getZoom() : 10;
                           zoomPopupScale = getZoomBasedInfoCardScale(currentZoom);
                           const combined = manualPopupScale * zoomPopupScale;
                           applyScaleVariable(combined);
                         };
                         const schedulePopupScaleRecompute = () => {
                           if (zoomScaleRafScheduled) return;
                           zoomScaleRafScheduled = true;
                           window.requestAnimationFrame(() => {
                             zoomScaleRafScheduled = false;
                             recomputePopupScale();
                           });
                         };

                         const bringOrderPopupToFront = (popup) => {
                           const popupEl = popup && typeof popup.getElement === 'function' ? popup.getElement() : null;
                           if (!popupEl) return;
                           if (activeOrderPopupElement && activeOrderPopupElement !== popupEl) {
                             activeOrderPopupElement.classList.remove('gawela-popup-front');
                           }
                           popupEl.classList.add('gawela-order-popup', 'gawela-popup-front');
                           activeOrderPopupElement = popupEl;
                         };

                         // Handle the X before SDK/document marker handlers can consume the gesture.
                         // Delegation survives popup DOM replacement and works for every order-card layer.
                         const findOrderCardClosePopup = evt => {
                           const target = evt && evt.target;
                           const button = target && typeof target.closest === 'function' ? target.closest('.gawela-info-card-close') : null;
                           if (!button) return null;
                           const element = button.closest('.gawela-order-popup');
                           return element && typeof element.__gawelaCloseCard === 'function' ? element : null;
                         };
                         let orderCardCloseGesture = false;
                         window.addEventListener('pointerdown', evt => {
                           if (evt.isPrimary === false) return;
                           orderCardCloseGesture = false;
                           const element = findOrderCardClosePopup(evt);
                           if (!element || (typeof evt.button === 'number' && evt.button !== 0)) return;
                           orderCardCloseGesture = true;
                           element.__gawelaCloseCard(evt);
                         }, true);
                         // A cancelled touch/pen gesture or focus loss may never produce a click.
                         // Do not let its click-through guard swallow a later keyboard action.
                         window.addEventListener('pointercancel', () => { orderCardCloseGesture = false; }, true);
                         window.addEventListener('blur', () => { orderCardCloseGesture = false; }, true);
                         ['pointerup', 'mousedown', 'mouseup', 'click'].forEach(type => {
                           window.addEventListener(type, evt => {
                             // Removing a popup retargets the release/click to the map underneath.
                             if (orderCardCloseGesture) {
                               evt.preventDefault();
                               evt.stopImmediatePropagation();
                               if (type === 'click') orderCardCloseGesture = false;
                               return;
                             }
                             if (type === 'click') {
                               const element = findOrderCardClosePopup(evt);
                               if (element) element.__gawelaCloseCard(evt);
                             }
                           }, true);
                         });

                         const enableOrderPopupInteraction = (popup) => {
                           const popupEl = popup && typeof popup.getElement === 'function' ? popup.getElement() : null;
                           if (!popupEl) return;
                           popupEl.classList.add('gawela-order-popup');
                           if (popupEl.dataset.gawelaWheelZoomBound !== 'true') {
                             popupEl.dataset.gawelaWheelZoomBound = 'true';
                             popupEl.addEventListener('wheel', (evt) => {
                               const target = evt && evt.target;
                               if (!target || typeof target.closest !== 'function' || !target.closest('.gawela-info-card')) return;
                               if (!Number.isFinite(evt.deltaY) || evt.deltaY === 0) return;
                               evt.preventDefault();
                               evt.stopPropagation();
                               const canvasRect = mapCanvas.getBoundingClientRect();
                               const point = [evt.clientX - canvasRect.left, evt.clientY - canvasRect.top];
                               const around = typeof map.unproject === 'function' ? map.unproject(point) : null;
                               changeMapZoom(evt.deltaY < 0 ? 0.75 : -0.75, around);
                             }, { passive: false });
                           }
                           {
                             const closeCard = evt => {
                               const button = evt.target && typeof evt.target.closest === 'function'
                                 ? evt.target.closest('.gawela-info-card-close') : null;
                               if (!button) return;
                               if (typeof evt.button === 'number' && evt.button !== 0) return;
                               evt.preventDefault();
                               evt.stopImmediatePropagation();
                               const orderId = String(popup.__gawelaOrderId || '');
                               if (orderId) {
                                 dismissedOrderPopupIds.add(orderId);
                                 if (stickyPopupOrderId === orderId) stickyPopupOrderId = '';
                                 // The selected order can have both an order marker and a route marker.
                                 // Their identical cards overlap; removing only the top one exposes the other.
                                 [markerMap.get(orderId), routeMarkerMap.get(orderId)].forEach(marker => {
                                   const otherPopup = marker && marker.getPopup();
                                   if (otherPopup && otherPopup !== popup) otherPopup.remove();
                                 });
                               }
                               if (activeOrderPopupElement === popupEl) activeOrderPopupElement = null;
                               popup.remove();
                             };
                             // Keep the element in place until click, so the release cannot click through to the map.
                             popupEl.__gawelaCloseCard = closeCard;
                             if (popupEl.dataset.gawelaCloseBound !== 'true') {
                               popupEl.dataset.gawelaCloseBound = 'true';
                               popupEl.addEventListener('click', evt => popupEl.__gawelaCloseCard(evt), true);
                             }
                           }
                           if (popupEl.dataset.gawelaProductsToggleBound !== 'true') {
                             popupEl.dataset.gawelaProductsToggleBound = 'true';
                             const findProductsToggle = (evt) => {
                               const target = evt && evt.target;
                               return target && typeof target.closest === 'function'
                                 ? target.closest('.gawela-info-card-products-toggle')
                                 : null;
                             };
                             const toggleProducts = (evt, toggle) => {
                               evt.preventDefault();
                               evt.stopPropagation();
                               bringOrderPopupToFront(popup);
                               const expanded = toggle.getAttribute('aria-expanded') === 'true';
                               popupEl.querySelectorAll('.gawela-info-card-product-extra').forEach(line => {
                                 line.hidden = expanded;
                               });
                               toggle.setAttribute('aria-expanded', expanded ? 'false' : 'true');
                               toggle.textContent = expanded ? 'Mehr anzeigen' : 'Weniger anzeigen';
                               window.requestAnimationFrame(() => {
                                 if (typeof popup.getLngLat === 'function' && typeof popup.setLngLat === 'function') {
                                   popup.setLngLat(popup.getLngLat());
                                 }
                                 scalePopupElement(popup);
                               });
                             };
                             popupEl.addEventListener('click', (evt) => {
                               const toggle = findProductsToggle(evt);
                               if (!toggle) return;
                               toggleProducts(evt, toggle);
                             }, true);
                           }
                           if (popupEl.dataset.gawelaBringToFrontBound === 'true') return;
                           popupEl.dataset.gawelaBringToFrontBound = 'true';
                           const activate = (evt) => {
                             evt.stopPropagation();
                             bringOrderPopupToFront(popup);
                           };
                           popupEl.addEventListener('pointerdown', activate);
                           popupEl.addEventListener('click', activate);
                         };

                         applyStyleThumbPreviews();

                         const clearMarkers = (arr) => {
                           arr.forEach(x => x.remove());
                           arr.length = 0;
                         };

                         const normalizeOverlapAddressPart = (value) => (value || '').toString().trim().toLowerCase();

                         const buildOverlapGroupKey = (marker) => {
                           if (!marker || typeof marker !== 'object') return '';
                           const street = normalizeOverlapAddressPart(marker.street);
                           const postalCodeCity = normalizeOverlapAddressPart(marker.postalCodeCity);
                           if (street && postalCodeCity) {
                             return `addr:${street}|${postalCodeCity}`;
                           }

                           // Manual tour stops have coordinates but no associated order address.
                           // Keep them in the layout and fan out coincident stops as well.
                           if (Number.isFinite(marker.lat) && Number.isFinite(marker.lon)) {
                             return `coord:${marker.lat}|${marker.lon}`;
                           }
                           return '';
                         };

                         const groupOverlappingMarkers = (markers) => {
                           const groups = new Map();
                           if (!Array.isArray(markers) || markers.length === 0) return groups;

                           markers.forEach((marker, index) => {
                             if (!marker || typeof marker.lat !== 'number' || typeof marker.lon !== 'number') return;
                             const key = buildOverlapGroupKey(marker);
                             if (!key) return;
                             if (!groups.has(key)) groups.set(key, []);
                             groups.get(key).push({ marker, index });
                           });

                           return groups;
                         };

                         const setHoveredOverlapGroupKey = (groupKey) => {
                           const nextKey = (groupKey || '').toString();
                           if (hoveredOverlapGroupKey === nextKey) return;
                           hoveredOverlapGroupKey = nextKey;
                           window.__gawelaHoveredOverlapGroupKey = nextKey;
                           scheduleMarkerFanOutRecompute();
                         };

                         const clearOverlapHoverReset = () => {
                           if (!overlapHoverResetHandle) return;
                           window.clearTimeout(overlapHoverResetHandle);
                           overlapHoverResetHandle = 0;
                         };

                         const scheduleOverlapHoverReset = () => {
                           if (!hoveredOverlapGroupKey || overlapHoverResetHandle) return;
                           overlapHoverResetHandle = window.setTimeout(() => {
                             overlapHoverResetHandle = 0;
                             setHoveredOverlapGroupKey('');
                           }, 140);
                         };

                         const handleOverlapPointerMove = (evt) => {
                           if (!hoveredOverlapGroupKey) return;
                           const pin = evt.target?.closest?.('[data-overlap-group-key]');
                           if (pin?.dataset.overlapGroupKey === hoveredOverlapGroupKey) {
                             clearOverlapHoverReset();
                           } else {
                             // Leaving the group must collapse it even when the pointer stays
                             // on the map. Continued movement must not postpone the timeout.
                             scheduleOverlapHoverReset();
                           }
                         };

                         const getOverlapRadiusPixels = (groupSize, isExpanded) => {
                           const zoom = (map && typeof map.getZoom === 'function') ? Number(map.getZoom()) : 10;
                           const normalizedZoom = Number.isFinite(zoom) ? zoom : 10;
                           const zoomFactor = Math.max(0.92, Math.min(1.25, 8.2 / Math.max(normalizedZoom, 6.5)));

                           if (isExpanded) {
                             const expandedRadius = 14 + (Math.max(0, groupSize - 2) * 3.5);
                             return Math.max(12, Math.min(28, expandedRadius * zoomFactor));
                           }

                           const compactRadius = 5 + (Math.max(0, groupSize - 2) * 1.5);
                           return Math.max(4, Math.min(11, compactRadius * zoomFactor));
                         };

                         const spreadOverlappingMarkers = (markers, expandedGroupKey, reserveRouteCenter = true) => {
                           if (!Array.isArray(markers) || markers.length === 0) return [];

                           const groups = groupOverlappingMarkers(markers);
                           // Keep free orders outside the route pins' fan-out at the same address.
                           const routeStops = window.__gawelaLastRoutePayload?.routeStops || [];
                           const routeGroups = reserveRouteCenter ? groupOverlappingMarkers(routeStops) : new Map();

                           const spreadMarkers = [];
                           groups.forEach((group, groupKey) => {
                              if (!Array.isArray(group) || group.length === 0) return;
                              const routeGroup = routeGroups.get(groupKey);
                              const hasRouteStop = !!routeGroup;
                              if (group.length === 1 && !hasRouteStop) {
                                spreadMarkers.push({
                                  ...group[0].marker,
                                  __overlapSourceIndex: group[0].index,
                                  __overlapGroupKey: groupKey,
                                  displayLat: group[0].marker.lat,
                                  displayLon: group[0].marker.lon
                                });
                                return;
                              }

                              const centerLat = group.reduce((sum, entry) => sum + Number(entry.marker.lat), 0) / group.length;
                              const centerLon = group.reduce((sum, entry) => sum + Number(entry.marker.lon), 0) / group.length;
                              const centerPoint = map.project([centerLon, centerLat]);
                              const routeRadius = routeGroup && routeGroup.length > 1
                                ? Math.max(getOverlapRadiusPixels(routeGroup.length, true), routeGroup.length * 16 * markerScale / Math.PI)
                                : 0;
                              const radiusPixels = hasRouteStop
                                ? routeRadius + Math.max(32, 32 * markerScale, (group.length * 24 * markerScale) / (2 * Math.PI))
                                : groupKey === expandedGroupKey
                                  ? Math.max(getOverlapRadiusPixels(group.length, true), group.length * 16 * markerScale / Math.PI)
                                  : getOverlapRadiusPixels(group.length, false);
                              const orderedGroup = group.length === 2 &&
                                group.every(entry => Number.isFinite(Number(entry.marker.deliveryNumber))) &&
                                group.every(entry => String(entry.marker.orderNumber || '') === String(group[0].marker.orderNumber || ''))
                                  ? [...group].sort((left, right) =>
                                      Number(left.marker.deliveryNumber) - Number(right.marker.deliveryNumber))
                                  : group;
                              // For two partial deliveries, delivery 1 starts on the left and
                              // subsequent deliveries continue to the right.
                              const angleOffset = orderedGroup.length === 2 ? Math.PI : -(Math.PI / 2);
                              orderedGroup.forEach((entry, index) => {
                                const angle = angleOffset + (((Math.PI * 2) / group.length) * index);
                                const displacedPoint = {
                                  x: centerPoint.x + (Math.cos(angle) * radiusPixels),
                                 y: centerPoint.y + (Math.sin(angle) * radiusPixels)
                               };
                               const displaced = map.unproject([displacedPoint.x, displacedPoint.y]);
                                spreadMarkers.push({
                                  ...entry.marker,
                                  __overlapSourceIndex: entry.index,
                                  __overlapGroupKey: groupKey,
                                  displayLat: displaced.lat,
                                  displayLon: displaced.lng
                                });
                              });
                            });

                           return spreadMarkers
                              .sort((left, right) => left.__overlapSourceIndex - right.__overlapSourceIndex)
                              .map(marker => {
                                const normalizedMarker = { ...marker };
                                delete normalizedMarker.__overlapSourceIndex;
                                return normalizedMarker;
                              });
                         };

                         const applyScreenCollisionLayout = (markers, collisionMarkers = markers) => {
                           if (!Array.isArray(markers) || markers.length < 2) return markers || [];
                           const candidates = collisionMarkers
                             .map((marker, index) => ({ marker, index }))
                             .filter(entry => entry.marker && Number.isFinite(Number(entry.marker.displayLat)) && Number.isFinite(Number(entry.marker.displayLon)))
                             .map(entry => ({
                               ...entry,
                               point: map.project([Number(entry.marker.displayLon), Number(entry.marker.displayLat)])
                             }));
                           if (candidates.length < 2) return markers;

                           const parent = candidates.map((_, index) => index);
                           const find = index => {
                             while (parent[index] !== index) {
                               parent[index] = parent[parent[index]];
                               index = parent[index];
                             }
                             return index;
                           };
                           const unite = (left, right) => {
                             const leftRoot = find(left);
                             const rightRoot = find(right);
                             if (leftRoot !== rightRoot) parent[rightRoot] = leftRoot;
                           };
                           const collisionDistance = Math.max(16, Math.min(23, 18 * markerScale));
                           const collisionDistanceSq = collisionDistance * collisionDistance;
                           for (let left = 0; left < candidates.length; left++) {
                             for (let right = left + 1; right < candidates.length; right++) {
                               const dx = candidates[left].point.x - candidates[right].point.x;
                               const dy = candidates[left].point.y - candidates[right].point.y;
                               const hasNew = candidates[left].marker.isNewXmlImport === true || candidates[right].marker.isNewXmlImport === true;
                               const overlaps = hasNew
                                 ? ((dx * dx) / Math.pow(30 * markerScale, 2)) + ((dy * dy) / Math.pow(55 * markerScale, 2)) <= 1
                                 : (dx * dx) + (dy * dy) <= collisionDistanceSq;
                               if (overlaps) unite(left, right);
                             }
                           }

                           const groups = new Map();
                           candidates.forEach((entry, index) => {
                             const root = find(index);
                             if (!groups.has(root)) groups.set(root, []);
                             groups.get(root).push(entry);
                           });

                           const result = markers.map(marker => ({
                             ...marker,
                             __screenClusterCount: 0,
                             __screenClusterHidden: false,
                             __screenClusterMembers: null
                           }));
                           const currentZoom = Number(map.getZoom());
                           const spiderfy = Number.isFinite(currentZoom) && currentZoom >= 15.5;
                           groups.forEach(group => {
                             if (!Array.isArray(group) || group.length < 2) return;
                             const members = group.map(entry => ({
                               id: entry.marker.id,
                               layer: entry.marker.__gawelaMarkerLayer,
                               isNewXmlImport: entry.marker.isNewXmlImport === true,
                               lat: Number(entry.marker.lat),
                               lon: Number(entry.marker.lon)
                             }));
                             const screenGroupKey = `screen:${members
                               .map(member => `${member.layer || 'marker'}:${member.id || ''}`)
                               .sort()
                               .join('|')}`;
                             const centerX = group.reduce((sum, entry) => sum + entry.point.x, 0) / group.length;
                             const centerY = group.reduce((sum, entry) => sum + entry.point.y, 0) / group.length;
                             if (spiderfy) {
                               const hasNew = members.some(member => member.isNewXmlImport);
                               if (hasNew) {
                                 // Reserve the entire footprint, including the lower NEW label and existing corner indicators.
                                 const columns = Math.ceil(Math.sqrt(group.length));
                                 const rows = Math.ceil(group.length / columns);
                                 group.forEach((entry, memberIndex) => {
                                   const displaced = map.unproject([
                                     centerX + ((memberIndex % columns) - ((columns - 1) / 2)) * 46 * markerScale,
                                     centerY + (Math.floor(memberIndex / columns) - ((rows - 1) / 2)) * 72 * markerScale
                                   ]);
                                   result[entry.index].displayLat = displaced.lat;
                                   result[entry.index].displayLon = displaced.lng;
                                 });
                                 return;
                               }
                               const radius = Math.max(22, Math.min(48, (group.length * 18 * markerScale) / Math.PI));
                               group.forEach((entry, memberIndex) => {
                                 const angle = -(Math.PI / 2) + (((Math.PI * 2) / group.length) * memberIndex);
                                 const displaced = map.unproject([
                                   centerX + (Math.cos(angle) * radius),
                                   centerY + (Math.sin(angle) * radius)
                                 ]);
                                 result[entry.index].displayLat = displaced.lat;
                                 result[entry.index].displayLon = displaced.lng;
                               });
                               return;
                             }

                             if (group.length === 2) {
                               const isExpanded = hoveredOverlapGroupKey === screenGroupKey;
                               const radius = members.some(member => member.isNewXmlImport) ? Math.max(18, 19 * markerScale) : isExpanded
                                 ? Math.max(12, 14 * markerScale)
                                 : Math.max(4, 5 * markerScale);
                               group.forEach((entry, memberIndex) => {
                                 const angle = memberIndex === 0 ? Math.PI : 0;
                                 const displaced = map.unproject([
                                   centerX + (Math.cos(angle) * radius),
                                   centerY
                                 ]);
                                 result[entry.index].displayLat = displaced.lat;
                                 result[entry.index].displayLon = displaced.lng;
                                 result[entry.index].__overlapGroupKey = screenGroupKey;
                               });
                               return;
                             }

                             const representative = [...group].sort((left, right) => {
                               const leftRoute = left.marker.__gawelaMarkerLayer === 'route' ? 1 : 0;
                               const rightRoute = right.marker.__gawelaMarkerLayer === 'route' ? 1 : 0;
                               return rightRoute - leftRoute || left.index - right.index;
                             })[0];
                             const center = map.unproject([centerX, centerY]);
                             result[representative.index].displayLat = center.lat;
                             result[representative.index].displayLon = center.lng;
                             result[representative.index].__screenClusterCount = group.length;
                             result[representative.index].__screenClusterMembers = members;
                             result[representative.index].__screenClusterNewXmlCount = members.filter(member => member.isNewXmlImport).length;
                             group.forEach(entry => {
                               if (entry.index !== representative.index) result[entry.index].__screenClusterHidden = true;
                             });
                           });
                           return result;
                         };

                          const resolveVisibleMarkerFanOut = () => {
                           const originalMarkers = window.__gawelaLastMarkers || [];
                           const routeStops = window.__gawelaLastRoutePayload?.routeStops || [];
                           // Route pins own their exact delivery identity. Other deliveries of
                           // the same order remain independent pins, even at identical coordinates.
                           const routeIds = new Set(routeStops.map(marker => String(marker.id || '').trim().toLowerCase()).filter(Boolean));
                           const seenOrderIds = new Set();
                           const freeMarkers = originalMarkers.filter(marker => {
                             const id = String(marker.id || '').trim().toLowerCase();
                             if (!id) return true;
                             if (routeIds.has(id) || seenOrderIds.has(id)) return false;
                             seenOrderIds.add(id);
                             return true;
                           });
                           // Free pins and planned route stops at the same address form one
                           // visual group. Both sides move away from the shared center so a
                           // route marker never remains hidden underneath a free pin.
                           const combinedMarkers = [
                             ...freeMarkers.map((marker, index) => ({ ...marker, __gawelaMarkerLayer: 'order', __gawelaLayerIndex: index })),
                             ...routeStops.map((marker, index) => ({ ...marker, __gawelaMarkerLayer: 'route', __gawelaLayerIndex: index }))
                           ];
                           // Cluster membership must use the compact layout. Hover expansion must
                           // not separate members first and thereby dissolve a numbered cluster.
                           const compactMarkers = spreadOverlappingMarkers(combinedMarkers, '', false);
                           return applyScreenCollisionLayout(
                             spreadOverlappingMarkers(combinedMarkers, hoveredOverlapGroupKey, false), compactMarkers);
                         };

                          const resolveVisibleMarkersForLayer = layer => resolveVisibleMarkerFanOut()
                           .filter(marker => marker.__gawelaMarkerLayer === layer)
                           .sort((left, right) => left.__gawelaLayerIndex - right.__gawelaLayerIndex);

                         const recomputeVisibleMarkerFanOut = () => {
                            const resolvedMarkers = resolveVisibleMarkerFanOut();
                           // The two layers arrive separately from the host. Hide free pins
                           // left from an earlier payload as soon as the route owns that ID.
                           const visibleOrderIds = new Set(resolvedMarkers.filter(marker => marker.__gawelaMarkerLayer === 'order').map(marker => marker.id));
                           mapMarkers.forEach(marker => {
                             marker.__gawelaDuplicateOrderPin = !visibleOrderIds.has(marker.__gawelaOrderId);
                             if (!marker.__gawelaDuplicateOrderPin) return;
                             const element = marker.getElement();
                             if (element && element.style) { element.style.display = 'none'; element.style.pointerEvents = 'none'; }
                             const popup = typeof marker.getPopup === 'function' ? marker.getPopup() : null;
                             if (popup) popup.remove();
                           });
                           routeStopHitTargets = [];
                           resolvedMarkers.forEach(markerData => {
                             const isRouteMarker = markerData.__gawelaMarkerLayer === 'route';
                             const marker = isRouteMarker
                               ? routeMarkerMap.get(markerData.id)
                               : markerMap.get(markerData.id);
                             if (!marker || !Number.isFinite(markerData.displayLat) || !Number.isFinite(markerData.displayLon)) {
                               return;
                             }

                             const markerElement = marker.getElement();
                             if (!marker.__gawelaDragging) {
                               marker.setLngLat([markerData.displayLon, markerData.displayLat]);
                             }
                             updateMarkerScreenClusterState(marker, markerData, isRouteMarker);
                             if (!isRouteMarker) return;
                             const position = marker.getLngLat();
                             routeStopHitTargets.push({ id: markerData.id, lat: position.lat, lon: position.lng });
                           });
                         };

                         const scheduleMarkerFanOutRecompute = () => {
                           if (markerFanOutRafScheduled) return;
                           markerFanOutRafScheduled = true;
                           window.requestAnimationFrame(() => {
                             markerFanOutRafScheduled = false;
                             recomputeVisibleMarkerFanOut();
                           });
                         };

                         const applyNewXmlBadge = (element, isNew, count = 0) => {
                           let badge = element.querySelector('.gawela-pin-new-badge');
                           let ring = element.querySelector('.gawela-pin-new-ring');
                           if (!isNew && count <= 0) {
                             if (badge) badge.remove();
                             if (ring) ring.remove();
                             return;
                           }
                           if (!ring) { ring = document.createElement('div'); ring.className = 'gawela-pin-new-ring'; element.appendChild(ring); }
                           if (!badge) { badge = document.createElement('div'); badge.className = 'gawela-pin-new-badge'; element.appendChild(badge); }
                           badge.textContent = 'NEU';
                           badge.title = count > 0 ? `${count} neue Aufträge in dieser Gruppe` : 'Neuer XML-Auftrag';
                         };
                         const updateMarkerScreenClusterState = (marker, markerData, isRouteMarker) => {
                           if (!marker || typeof marker.getElement !== 'function') return;
                           const markerElement = marker.getElement();
                           if (!markerElement) return;
                           const hidden = markerData && markerData.__screenClusterHidden === true;
                           const count = markerData ? Number(markerData.__screenClusterCount) : 0;
                           applyNewXmlBadge(markerElement, markerData && markerData.isNewXmlImport === true,
                             markerData ? Number(markerData.__screenClusterNewXmlCount) || 0 : 0);
                           markerElement.style.display = hidden ? 'none' : '';
                           markerElement.style.pointerEvents = hidden ? 'none' : 'auto';
                           marker.__gawelaScreenClusterMembers = count > 1 && Array.isArray(markerData.__screenClusterMembers)
                             ? markerData.__screenClusterMembers
                             : null;
                           markerElement.dataset.overlapGroupKey = markerData && markerData.__overlapGroupKey
                             ? String(markerData.__overlapGroupKey)
                             : '';
                           let badge = markerElement.querySelector('.gawela-pin-cluster-badge');
                           if (count > 1 && !hidden) {
                             if (!badge) {
                               badge = document.createElement('div');
                               badge.className = 'gawela-pin-cluster-badge';
                               markerElement.appendChild(badge);
                             }
                             badge.textContent = String(count);
                             markerElement.setAttribute('aria-label', `${count} Aufträge an dieser Kartenposition`);
                           } else if (badge) {
                             badge.remove();
                             markerElement.removeAttribute('aria-label');
                           }
                           if (typeof marker.setDraggable === 'function') {
                             marker.setDraggable(false);
                           }
                         };

                         const zoomToScreenCluster = marker => {
                           const members = marker && Array.isArray(marker.__gawelaScreenClusterMembers)
                             ? marker.__gawelaScreenClusterMembers
                             : [];
                           if (members.length < 2) return false;
                           const bounds = new ttSdk.LngLatBounds();
                           let validCount = 0;
                           members.forEach(member => {
                             if (!member || !Number.isFinite(member.lat) || !Number.isFinite(member.lon)) return;
                             bounds.extend([member.lon, member.lat]);
                             validCount++;
                           });
                           if (validCount < 2) return false;
                           const nextZoom = Math.min(15.5, Math.max(Number(map.getZoom()) + 2, 12));
                           map.fitBounds(bounds, { padding: 80, maxZoom: nextZoom, duration: 420 });
                           return true;
                         };

                         const selectRouteStopNearPoint = (point) => {
                           if (suppressRoutePointerClick) return true;
                           if (!point || !Number.isFinite(point.x) || !Number.isFinite(point.y)) return false;
                           if (!Array.isArray(routeStopHitTargets) || routeStopHitTargets.length === 0) return false;

                           const thresholdPx = Math.max(14, Math.min(26, 16 * markerScale));
                           const thresholdSq = thresholdPx * thresholdPx;
                           let best = null;
                           let bestDistSq = Number.POSITIVE_INFINITY;

                           routeStopHitTargets.forEach(stop => {
                             if (!stop || !stop.id || !Number.isFinite(stop.lat) || !Number.isFinite(stop.lon)) return;
                             const projected = map.project([stop.lon, stop.lat]);
                             const dx = projected.x - point.x;
                             const dy = projected.y - point.y;
                             const distSq = (dx * dx) + (dy * dy);
                             if (distSq < bestDistSq) {
                               bestDistSq = distSq;
                               best = stop;
                             }
                           });

                           if (!best || bestDistSq > thresholdSq) return false;
                           if (window.chrome && window.chrome.webview) {
                             window.chrome.webview.postMessage(`routeSelect:${best.id}`);
                           }
                           return true;
                         };

                         let routePointerGesture = null;
                         let suppressRoutePointerClick = false;
                         const routeMarkerFromEvent = evt => {
                           const target = evt && evt.target;
                           // SDK popups may be descendants of the marker element. Their buttons
                           // must reach the popup handlers rather than selecting the route on pointerup.
                           if (target && typeof target.closest === 'function' && target.closest('.gawela-info-card')) return null;
                           const element = target && typeof target.closest === 'function'
                             ? target.closest('[data-gawela-route-stop-id]') : null;
                           return element ? routeMarkerMap.get(element.dataset.gawelaRouteStopId) : null;
                         };
                         const ensureRouteStopCanvasClickBinding = () => {
                           if (routeStopCanvasClickBound) return;
                           // Capture on the document survives SDK propagation handling and marker DOM replacement.
                           document.addEventListener('pointerdown', evt => {
                             routePointerGesture = null;
                             suppressRoutePointerClick = false;
                             if (evt.button !== 0) return;
                             const marker = routeMarkerFromEvent(evt);
                             if (!marker) return;
                             routePointerGesture = { id: marker.__gawelaOrderId, pointerId: evt.pointerId,
                               x: evt.clientX, y: evt.clientY };
                           }, true);
                           document.addEventListener('pointercancel', () => {
                             routePointerGesture = null;
                             suppressRoutePointerClick = true;
                           }, true);
                           document.addEventListener('pointerup', evt => {
                             const gesture = routePointerGesture;
                             if (!gesture || gesture.pointerId !== evt.pointerId) return;
                             routePointerGesture = null;
                             suppressRoutePointerClick = true;
                             const dx = evt.clientX - gesture.x;
                             const dy = evt.clientY - gesture.y;
                             const marker = routeMarkerMap.get(gesture.id);
                             if (evt.button !== 0 || dx * dx + dy * dy > 36 || !marker || marker.__gawelaDragging) return;
                             marker.__gawelaSelectRouteStop();
                           }, true);
                           document.addEventListener('click', evt => {
                             const marker = routeMarkerFromEvent(evt);
                             if (!marker) return;
                             evt.stopImmediatePropagation();
                             evt.preventDefault();
                             if (evt.button !== 0) return;
                             if (evt.detail === 0) {
                               marker.__gawelaSelectRouteStop();
                             } else if (!suppressRoutePointerClick) marker.__gawelaSelectRouteStop();
                             suppressRoutePointerClick = false;
                           }, true);
                           map.on('click', (evt) => {
                             if (!evt || !evt.point) return;
                             selectRouteStopNearPoint(evt.point);
                           });
                           routeStopCanvasClickBound = true;
                         };

                         const normalizeShape = (shape) => {
                           const s = (shape || '').toString().toLowerCase();
                           if (s === 'triangle' || s === 'square' || s === 'circle') return s;
                           return 'circle';
                         };

                         const avisoBadgeClass = (avisoStatus) => {
                           const s = (avisoStatus || '').toString().trim().toLowerCase();
                           if (s.includes('best') || s.includes('voll') || s.includes('komplett')) return 'gawela-pin-badge-aviso-full';
                           if (s.includes('inform') || s.includes('teil')) return 'gawela-pin-badge-aviso-partial';
                           return 'gawela-pin-badge-aviso-none';
                         };

                         const buildMarkerElement = (m, isRouteMarker) => {
                           const wrap = document.createElement('div');
                           wrap.className = 'gawela-pin-wrap';
                           if (m && m.isDimmed) wrap.classList.add('gawela-pin-dimmed');
                           if (m && m.isBatchSelected) wrap.classList.add('gawela-pin-selected');

                           const shape = normalizeShape(m ? m.shape : null);
                           const color = (m && m.color) ? m.color : '#2563EB';
                           wrap.classList.add(`gawela-pin-wrap-${shape}`);

                           const highlightRing = document.createElement('div');
                           highlightRing.className = 'gawela-pin-highlight-ring';
                           wrap.appendChild(highlightRing);
                           applyNewXmlBadge(wrap, m && m.isNewXmlImport === true);

                           if (shape === 'triangle') {
                             const triangleOutline = document.createElement('div');
                             triangleOutline.className = 'gawela-pin-triangle-outline';
                             wrap.appendChild(triangleOutline);
                           }

                           const pin = document.createElement('div');
                           pin.className = `gawela-pin gawela-pin-${shape}`;
                           if (shape === 'triangle') {
                             pin.style.borderBottomColor = color;
                           } else {
                             pin.style.background = color;
                           }
                           wrap.appendChild(pin);

                        if (m && m.hasPendingPreparation) {
                             const pattern = document.createElement('div');
                             pattern.className = shape === 'triangle'
                               ? 'gawela-pin-pattern-triangle'
                               : 'gawela-pin-pattern';
                             const fill = document.createElement('div');
                             fill.className = 'gawela-pin-pattern-fill';
                             pattern.appendChild(fill);
                             if (shape === 'triangle') {
                               wrap.appendChild(pattern);
                             } else {
                               pin.appendChild(pattern);
                             }
                          }

                          if (m && m.istVorauszahlung) {
                            const prepayment = document.createElement('div');
                            prepayment.className = 'gawela-pin-prepayment-badge';
                            prepayment.textContent = 'V';
                            wrap.appendChild(prepayment);
                          }

                        const badges = document.createElement('div');
                         badges.className = 'gawela-pin-badges';

                         const labelText = isRouteMarker && m && m.label
                           ? String(m.label).trim()
                           : '';
                         if (labelText.length > 0) {
                           const label = document.createElement('div');
                           label.className = shape === 'triangle'
                             ? 'gawela-pin-label gawela-pin-label-triangle'
                             : 'gawela-pin-label';
                           label.textContent = labelText;
                           wrap.appendChild(label);
                         }

                         if (m && m.isAssigned) {
                           const aviso = document.createElement('div');
                             aviso.className = `gawela-pin-badge ${avisoBadgeClass(m.avisoStatus)}`;
                             badges.appendChild(aviso);
                           }

                           if (badges.children.length > 0) {
                             wrap.appendChild(badges);
                           }

                           return wrap;
                         };

                         const buildCompanyMarkerElement = () => {
                           const el = document.createElement('div');
                           el.className = 'gawela-company-marker';
                           el.innerHTML = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M12 3.2L3 10.6h2v9.2h5.6v-5.4h2.8v5.4H19v-9.2h2L12 3.2z"/></svg>';
                           return el;
                         };

                         const createScaledPopupHtml = (contentHtml) => (contentHtml || '').toString();

                         const applyMarkerStackOrder = (marker, zIndex, layerClass) => {
                           if (!marker || typeof marker.getElement !== 'function') return;
                           const markerEl = marker.getElement();
                           if (!markerEl) return;
                           const zIndexValue = String(zIndex);
                           markerEl.style.zIndex = zIndexValue;
                           if (layerClass) {
                             markerEl.classList.add(layerClass);
                           }
                           const hostEl = markerEl.parentElement;
                           if (hostEl) {
                             hostEl.style.zIndex = zIndexValue;
                             if (layerClass) {
                               hostEl.classList.add(layerClass);
                             }
                           }
                         };

                         const escapeHtml = (value) => {
                           const text = (value ?? '').toString();
                           return text
                             .replaceAll('&', '&amp;')
                             .replaceAll('<', '&lt;')
                             .replaceAll('>', '&gt;')
                             .replaceAll('"', '&quot;')
                             .replaceAll("'", '&#39;');
                         };

                         const buildPinPopupHtml = (m) => {
                           const showName = !(m && m.showName === false);
                           const showOrderNumber = !!(m && m.showOrderNumber);
                           const showStreet = !(m && m.showStreet === false);
                           const showPostalCodeCity = !!(m && m.showPostalCodeCity);
                           const showNotes = !!(m && m.showNotes);
                           const showProducts = !!(m && m.showProducts);
                           const showTotalWeight = !!(m && m.showTotalWeight);

                           const customer = m && m.customer ? String(m.customer).trim() : '';
                           const markerId = m && m.id ? String(m.id).trim() : '';
                           const rawOrderId = m && m.orderNumber ? String(m.orderNumber).trim() : markerId;
                           const orderId = rawOrderId.toLowerCase().startsWith('manual:') ? '' : rawOrderId;
                           const street = m && m.street ? String(m.street).trim() : '';
                           const postalCodeCity = m && m.postalCodeCity ? String(m.postalCodeCity).trim() : '';
                           const notes = m && m.notes ? String(m.notes).trim() : '';
                           const totalWeightKgText = m && m.totalWeightKgText ? String(m.totalWeightKgText).trim() : '';
                           const deliveryDate = m && m.deliveryDate ? String(m.deliveryDate).trim() : '';
                           const deliveryPeriod = m && m.deliveryPeriod ? String(m.deliveryPeriod).trim() : '';
                           const deliveryCanOccurEarlier = !!(m && m.deliveryCanOccurEarlier);
                           const isAlternativeLiefertour = !!(m && m.isAlternativeLiefertour);
                           const products = Array.isArray(m && m.products)
                             ? m.products.map(x => (x ?? '').toString().trim()).filter(x => x.length > 0)
                             : [];
                           const cardName = showName && customer.length > 0
                             ? customer
                             : (orderId.length > 0 ? `Auftrag ${orderId}` : 'Stopp');
                           const headerBadge = showOrderNumber && orderId.length > 0
                             ? `<span class='gawela-info-card-badge'>${escapeHtml(orderId)}</span>`
                             : '';
                           const headerNotes = showNotes && notes.length > 0
                             ? `<p class='gawela-info-card-notes'>${escapeHtml(notes)}</p>`
                             : '';

                           const sections = [];

                           const addressLines = [];
                           if (showStreet && street.length > 0) addressLines.push(street);
                           if (showPostalCodeCity && postalCodeCity.length > 0) addressLines.push(postalCodeCity);
                           if (addressLines.length > 0) {
                             sections.push(
                               `<section class='gawela-info-card-section'><div class='gawela-info-card-icon-wrap'><img src='__INFO_ICON_LOCATION__' alt='' /></div><div>${addressLines.map(line => `<p class='gawela-info-card-line'>${escapeHtml(line)}</p>`).join('')}</div></section>`
                             );
                           }

                           if (showProducts && products.length > 0) {
                             const visibleProductLines = products.slice(0, 2)
                               .map(line => `<p class='gawela-info-card-line'>${escapeHtml(line)}</p>`)
                               .join('');
                             const additionalProductLines = products.slice(2)
                               .map(line => `<p class='gawela-info-card-line gawela-info-card-product-extra' hidden>${escapeHtml(line)}</p>`)
                               .join('');
                             const productsToggle = products.length > 2
                               ? `<button type='button' class='gawela-info-card-products-toggle' aria-expanded='false'>Mehr anzeigen</button>`
                               : '';
                             sections.push(
                               `<section class='gawela-info-card-section'><div class='gawela-info-card-icon-wrap'><img src='__INFO_ICON_PRODUCTS__' alt='' /></div><div><p class='gawela-info-card-label'>Produkte</p>${visibleProductLines}${additionalProductLines}${productsToggle}</div></section>`
                             );
                           }

                           if (showTotalWeight && totalWeightKgText.length > 0) {
                             sections.push(
                               `<section class='gawela-info-card-section gawela-info-card-section-weight'><div class='gawela-info-card-icon-wrap'><img src='__INFO_ICON_WEIGHT__' alt='' /></div><div><p class='gawela-info-card-weight'><strong>${escapeHtml(totalWeightKgText)} kg</strong></p></div></section>`
                             );
                           }

                           if (isAlternativeLiefertour) {
                             sections.push(`<section class='gawela-info-card-section'><div><p class='gawela-info-card-line'>Evtl. Liefertour</p></div></section>`);
                           }

                           const dateKind = m && ['fixed', 'provisional', 'planned', 'confirmed'].includes(m.deliveryDateKind) ? m.deliveryDateKind : 'planned';
                           const dateLabel = dateKind === 'fixed' ? '🔒 FIX' : dateKind === 'confirmed' ? 'Bestätigt' : dateKind === 'provisional' ? 'Provisorisch' : 'Geplant';
                           const headerDelivery = [
                             deliveryDate.length > 0
                               ? `<p class='gawela-info-card-delivery gawela-info-card-delivery-${dateKind}'>${dateLabel} · ${escapeHtml(deliveryDate)}</p>`
                               : '',
                             deliveryPeriod.length > 0
                               ? `<p class='${deliveryDate.length > 0 ? 'gawela-info-card-delivery-secondary' : 'gawela-info-card-delivery-period'}'>Zeitraum · ${escapeHtml(deliveryPeriod)}</p>`
                               : '',
                             deliveryDate.length > 0 && deliveryCanOccurEarlier
                               ? `<p class='gawela-info-card-delivery-secondary'>Früher möglich</p>`
                               : ''
                           ].join('');
                           return `<div class='gawela-info-card'><header class='gawela-info-card-header'><div class='gawela-info-card-heading'><h4 class='gawela-info-card-name'>${escapeHtml(cardName)}</h4>${headerDelivery}${headerNotes}</div><div class='gawela-info-card-actions'>${headerBadge}<button type='button' class='gawela-info-card-close' aria-label='Infokarte schließen' title='Infokarte schließen'>×</button></div></header>${sections.join('')}</div><div class='gawela-info-card-tail-wrap'><div class='gawela-info-card-tail'></div></div>`;
                         };

                         const applyBaseStyle = () => {
                           const normalized = (mapState.style || '').toLowerCase();
                           if (normalized === 'satellite') {
                            map.setStyle(resolveSatelliteStyleUrl());
                             return;
                           }

                           const styleUri = resolveVectorStyleUri(normalized);
                           map.setStyle(styleUri);
                         };

                         const ensureRouteLayer = (coordinates, colorHex) => {
                           const sourceId = 'gawela-route-source';
                           const casingLayerId = 'gawela-route-casing-layer';
                           const layerId = 'gawela-route-layer';

                           if (!Array.isArray(coordinates) || coordinates.length < 2) {
                             if (map.getLayer(casingLayerId)) map.removeLayer(casingLayerId);
                             if (map.getLayer(layerId)) map.removeLayer(layerId);
                             if (map.getSource(sourceId)) map.removeSource(sourceId);
                             return;
                           }

                           const data = {
                             type: 'Feature',
                             geometry: {
                               type: 'LineString',
                               coordinates
                             }
                           };

                           const existingSource = map.getSource(sourceId);
                           if (existingSource && typeof existingSource.setData === 'function') {
                             existingSource.setData(data);
                           } else {
                             if (existingSource) {
                               try { map.removeSource(sourceId); } catch (_) {}
                             }
                             map.addSource(sourceId, { type: 'geojson', data });
                           }

                           if (!map.getLayer(casingLayerId)) {
                             map.addLayer({
                               id: casingLayerId,
                               type: 'line',
                               source: sourceId,
                               layout: {
                                 'line-cap': 'round',
                                 'line-join': 'round'
                               },
                               paint: {
                                 'line-color': '#ffffff',
                                 'line-width': 10,
                                 'line-opacity': 0.9
                               }
                             });
                           }

                           if (!map.getLayer(layerId)) {
                             map.addLayer({
                               id: layerId,
                               type: 'line',
                               source: sourceId,
                               layout: {
                                 'line-cap': 'round',
                                 'line-join': 'round'
                               },
                               paint: {
                                 'line-color': colorHex || '#1d4ed8',
                                 'line-width': 6,
                                 'line-opacity': 0.95
                               }
                             });
                           } else {
                             map.setPaintProperty(layerId, 'line-color', colorHex || '#1d4ed8');
                           }
                         };

                         const setBaseRouteStyleForTraffic = (hasTrafficSegments) => {
                           const casingLayerId = 'gawela-route-casing-layer';
                           const layerId = 'gawela-route-layer';
                           if (map.getLayer(casingLayerId)) {
                             try {
                               map.setPaintProperty(casingLayerId, 'line-width', 10);
                               map.setPaintProperty(casingLayerId, 'line-opacity', 0.9);
                             } catch (_) {
                               // ignore temporary style transition errors
                             }
                           }

                           if (!map.getLayer(layerId)) {
                             return;
                           }

                           try {
                             map.setPaintProperty(layerId, 'line-width', 6);
                             map.setPaintProperty(layerId, 'line-opacity', hasTrafficSegments ? 0.88 : 0.95);
                           } catch (_) {
                             // ignore temporary style transition errors
                           }
                         };

                         const routeTrafficSourceId = 'gawela-route-traffic-source';
                         const routeTrafficCasingLayerId = 'gawela-route-traffic-casing-layer';
                         const routeTrafficLayerId = 'gawela-route-traffic-layer';

                         const clearTrafficRouteLayers = () => {
                           if (map.getLayer(routeTrafficLayerId)) map.removeLayer(routeTrafficLayerId);
                           if (map.getLayer(routeTrafficCasingLayerId)) map.removeLayer(routeTrafficCasingLayerId);
                           if (map.getSource(routeTrafficSourceId)) map.removeSource(routeTrafficSourceId);
                         };

                         const trafficColorForLevel = (trafficLevel) => {
                           const level = (trafficLevel || '').toString().trim().toLowerCase();
                           if (!level) return '#1d4ed8';

                           if (level === '0') return '#38bdf8';
                           if (level === '1') return '#1d4ed8';
                           if (level === '2') return '#f59e0b';
                           if (level === '3') return '#dc2626';

                           if (level === 'freeflow' || level === 'free') return '#38bdf8';
                           if (level === 'light' || level === 'low' || level === 'leicht') return '#1d4ed8';
                           if (level === 'moderate' || level === 'medium' || level === 'mittel') {
                             return '#f59e0b';
                           }
                           if (level === 'heavy' || level === 'high' || level === 'stark' || level === 'congested') {
                             return '#ea580c';
                           }
                           if (level === 'blocked' || level === 'severe' || level === 'jam' || level === 'jammed' || level === 'roadclosure' || level === 'stationary' || level === 'heavilycongested' || level === 'stopandgo' || level === 'stau') {
                             return '#dc2626';
                           }

                           const numeric = Number(level);
                           if (Number.isFinite(numeric)) {
                             if (numeric <= 0) return '#38bdf8';
                             if (numeric <= 1) return '#1d4ed8';
                             if (numeric <= 2) return '#f59e0b';
                             return '#dc2626';
                           }

                           return '#1d4ed8';
                         };

                         const trafficSeverityForLevel = (trafficLevel) => {
                           const level = (trafficLevel || '').toString().trim().toLowerCase();
                           if (!level) return 0;

                           if (level === '0') return 0;
                           if (level === '1') return 1;
                           if (level === '2') return 2;
                           if (level === '3') return 3;

                           if (level === 'freeflow' || level === 'free') return 0;
                           if (level === 'light' || level === 'low' || level === 'leicht') return 1;
                           if (level === 'moderate' || level === 'medium' || level === 'mittel') return 1;
                           if (level === 'heavy' || level === 'high' || level === 'stark' || level === 'congested') return 2;
                           if (level === 'blocked' || level === 'severe' || level === 'jam' || level === 'jammed' || level === 'roadclosure' || level === 'stationary' || level === 'heavilycongested' || level === 'stopandgo' || level === 'stau') return 3;

                           const numeric = Number(level);
                           if (Number.isFinite(numeric)) {
                             if (numeric <= 0) return 0;
                             if (numeric <= 1) return 1;
                             if (numeric <= 2) return 2;
                             return 3;
                           }

                           return 0;
                         };

                         const renderTrafficRouteSegments = (path, trafficSegments) => {
                           if (!Array.isArray(path) || path.length < 2 || !Array.isArray(trafficSegments) || trafficSegments.length === 0) {
                             clearTrafficRouteLayers();
                             setBaseRouteStyleForTraffic(false);
                             return;
                           }

                           const maxIndex = path.length - 1;
                           const rawSegments = trafficSegments
                             .map(segment => {
                               const startIndex = Number(segment && segment.startIndex);
                               const endIndex = Number(segment && segment.endIndex);
                               if (!Number.isFinite(startIndex) || !Number.isFinite(endIndex)) {
                                 return null;
                               }

                               return {
                                 startIndex: Math.floor(startIndex),
                                 endIndex: Math.floor(endIndex),
                                 trafficLevel: segment && segment.trafficLevel ? String(segment.trafficLevel) : 'unknown'
                               };
                             })
                             .filter(x => !!x);

                           const rawMaxEnd = rawSegments.reduce((acc, x) => Math.max(acc, x.endIndex), 0);
                           const needsIndexScaling = rawMaxEnd > (maxIndex * 1.5);
                           const scaleFactor = needsIndexScaling && rawMaxEnd > 0 ? (maxIndex / rawMaxEnd) : 1;

                           const normalized = rawSegments
                             .map(segment => {
                               const scaledStart = Math.floor(segment.startIndex * scaleFactor);
                               const scaledEnd = Math.floor(segment.endIndex * scaleFactor);
                               const from = Math.max(0, Math.min(maxIndex - 1, scaledStart));
                               const to = Math.max(from + 1, Math.min(maxIndex, scaledEnd));
                               if (to <= from) {
                                 return null;
                               }

                               return {
                                 startIndex: from,
                                 endIndex: to,
                                 trafficLevel: segment.trafficLevel
                               };
                             })
                             .filter(x => !!x)
                             .sort((a, b) => a.startIndex - b.startIndex);

                           const features = normalized
                             .map(segment => {
                               const coords = path.slice(segment.startIndex, segment.endIndex + 1);
                               if (coords.length < 2) return null;
                               return {
                                 type: 'Feature',
                                 properties: {
                                   trafficColor: trafficColorForLevel(segment.trafficLevel),
                                   trafficSeverity: trafficSeverityForLevel(segment.trafficLevel)
                                 },
                                 geometry: {
                                   type: 'LineString',
                                   coordinates: coords
                                 }
                               };
                             })
                             .filter(x => !!x);

                           if (features.length === 0) {
                             clearTrafficRouteLayers();
                             setBaseRouteStyleForTraffic(false);
                             return;
                           }

                           const featureCollection = { type: 'FeatureCollection', features };
                           const existingSource = map.getSource(routeTrafficSourceId);
                           if (existingSource && typeof existingSource.setData === 'function') {
                             existingSource.setData(featureCollection);
                           } else {
                             if (existingSource) {
                               try { map.removeSource(routeTrafficSourceId); } catch (_) {}
                             }
                             map.addSource(routeTrafficSourceId, {
                               type: 'geojson',
                               data: featureCollection
                             });
                           }

                           if (!map.getLayer(routeTrafficCasingLayerId)) {
                             map.addLayer({
                               id: routeTrafficCasingLayerId,
                               type: 'line',
                               source: routeTrafficSourceId,
                               layout: { 'line-cap': 'round', 'line-join': 'round' },
                               paint: {
                               'line-color': '#111827',
                               'line-width': ['interpolate', ['linear'], ['zoom'], 7, 6.5, 10, 7.5, 13, 8.5],
                               'line-opacity': 0.75
                             }
                           });
                         }

                           if (!map.getLayer(routeTrafficLayerId)) {
                             map.addLayer({
                               id: routeTrafficLayerId,
                               type: 'line',
                               source: routeTrafficSourceId,
                               layout: { 'line-cap': 'round', 'line-join': 'round' },
                               paint: {
                               'line-color': ['coalesce', ['get', 'trafficColor'], '#f59e0b'],
                               'line-width': [
                                 'interpolate',
                                 ['linear'],
                                 ['zoom'],
                                 7, [
                                   '+',
                                   4.8,
                                   ['match', ['coalesce', ['get', 'trafficSeverity'], 1], 0, -0.2, 1, 0.0, 2, 0.2, 0.4]
                                 ],
                                 10, [
                                   '+',
                                   5.5,
                                   ['match', ['coalesce', ['get', 'trafficSeverity'], 1], 0, -0.3, 1, 0.0, 2, 0.3, 0.6]
                                 ],
                                 13, [
                                   '+',
                                   6.3,
                                   ['match', ['coalesce', ['get', 'trafficSeverity'], 1], 0, -0.3, 1, 0.0, 2, 0.4, 0.7]
                                 ]
                               ],
                               'line-opacity': [
                                 'match',
                                 ['coalesce', ['get', 'trafficSeverity'], 1],
                                 0, 0.92,
                                 1, 0.97,
                                 2, 1.0,
                                 1.0
                               ]
                             }
                           });
                         }

                           setBaseRouteStyleForTraffic(true);
                         };

                         const setLayerVisible = (layerId, visible) => {
                           if (!map.getLayer(layerId)) {
                             return;
                           }
                           map.setLayoutProperty(layerId, 'visibility', visible ? 'visible' : 'none');
                         };

                         const blockedTrafficLayers = new Set();
                         const trafficErrorMessages = new Map();
                         const retryTrafficLayer = kind => {
                           blockedTrafficLayers.delete(kind);
                           trafficErrorMessages.delete(kind);
                           setTrafficStatus([...trafficErrorMessages.values()].join(' | '));
                         };
                         const removeTrafficLayer = kind => {
                           const id = `gawela-traffic-${kind}`;
                           if (map.getLayer(id + '-layer')) map.removeLayer(id + '-layer');
                           if (map.getSource(id + '-source')) map.removeSource(id + '-source');
                         };
                         const ensureTrafficLayers = () => {
                           if (!mapState.trafficFlow || blockedTrafficLayers.has('flow')) removeTrafficLayer('flow');
                           if (!mapState.trafficIncidents || blockedTrafficLayers.has('incidents')) removeTrafficLayer('incidents');
                           if (mapState.trafficFlow && !blockedTrafficLayers.has('flow') && !map.getSource('gawela-traffic-flow-source')) {
                             map.addSource('gawela-traffic-flow-source', {
                               type: 'raster',
                               tiles: [`https://api.tomtom.com/traffic/map/4/tile/flow/relative0/{z}/{x}/{y}.png?tileSize=${preferredTileSize}&style=main&key=${encodeURIComponent(apiKey)}`],
                               tileSize: preferredTileSize
                             });
                           }
                           if (mapState.trafficFlow && !blockedTrafficLayers.has('flow') && !map.getLayer('gawela-traffic-flow-layer')) {
                             map.addLayer({
                               id: 'gawela-traffic-flow-layer',
                               type: 'raster',
                               source: 'gawela-traffic-flow-source',
                               layout: { visibility: 'visible' },
                               paint: { 'raster-opacity': 0.65 }
                             });
                           }

                           if (mapState.trafficIncidents && !blockedTrafficLayers.has('incidents') && !map.getSource('gawela-traffic-incidents-source')) {
                             map.addSource('gawela-traffic-incidents-source', {
                               type: 'raster',
                               tiles: [`https://api.tomtom.com/traffic/map/4/tile/incidents/s1/{z}/{x}/{y}.png?tileSize=${preferredTileSize}&key=${encodeURIComponent(apiKey)}`],
                               tileSize: preferredTileSize
                             });
                           }
                           if (mapState.trafficIncidents && !blockedTrafficLayers.has('incidents') && !map.getLayer('gawela-traffic-incidents-layer')) {
                             map.addLayer({
                               id: 'gawela-traffic-incidents-layer',
                               type: 'raster',
                               source: 'gawela-traffic-incidents-source',
                               paint: { 'raster-opacity': 0.95 }
                             });
                           }
                         };

                         const applyTrafficLayers = () => {
                           ensureTrafficLayers();
                           setLayerVisible('gawela-traffic-flow-layer', mapState.trafficFlow);
                           setLayerVisible('gawela-traffic-incidents-layer', mapState.trafficIncidents);
                           ensureRouteLayersOnTop();
                         };

                         const ensureRouteLayersOnTop = () => {
                           try {
                             const routeLayerId = 'gawela-route-layer';
                             const routeCasingLayerId = 'gawela-route-casing-layer';
                             if (map.getLayer(routeCasingLayerId)) {
                               map.moveLayer(routeCasingLayerId);
                             }
                             if (map.getLayer(routeLayerId)) {
                               map.moveLayer(routeLayerId);
                             }

                             [
                               routeTrafficCasingLayerId,
                               routeTrafficLayerId
                             ].forEach(id => {
                               if (map.getLayer(id)) {
                                 map.moveLayer(id);
                               }
                             });

                             if (map.getLayer(plannedTourOverlaysOutlineBaseLayerId)) {
                               map.moveLayer(plannedTourOverlaysOutlineBaseLayerId);
                             }
                             if (map.getLayer(plannedTourOverlaysBaseLayerId)) {
                               map.moveLayer(plannedTourOverlaysBaseLayerId);
                             }
                             if (map.getLayer(plannedTourOverlaysOutlineHoverLayerId)) {
                               map.moveLayer(plannedTourOverlaysOutlineHoverLayerId);
                             }
                             if (map.getLayer(plannedTourOverlaysHoverLayerId)) {
                               map.moveLayer(plannedTourOverlaysHoverLayerId);
                             }
                             if (map.getLayer(plannedTourOverlaysOutlineSelectedLayerId)) {
                               map.moveLayer(plannedTourOverlaysOutlineSelectedLayerId);
                             }
                             if (map.getLayer(plannedTourOverlaysSelectedLayerId)) {
                               map.moveLayer(plannedTourOverlaysSelectedLayerId);
                             }

                             // The actual WEBFLEET trace remains the foremost route layer,
                             // so it is visible and hoverable even where it matches the planned tour.
                             ['gawela-fleet-track-outline-layer', 'gawela-fleet-track-layer'].forEach(id => {
                               if (map.getLayer(id)) {
                                 map.moveLayer(id);
                               }
                             });
                           } catch (_) {
                             // ignore ordering errors if style is in transition
                           }
                         };

                         const plannedTourOverlaysSourceId = 'gawela-planned-tour-overlays-source';
                         const plannedTourOverlaysHitLayerId = 'gawela-planned-tour-overlays-hit-layer';
                         const plannedTourOverlaysOutlineBaseLayerId = 'gawela-planned-tour-overlays-outline-base-layer';
                         const plannedTourOverlaysBaseLayerId = 'gawela-planned-tour-overlays-base-layer';
                         const plannedTourOverlaysOutlineHoverLayerId = 'gawela-planned-tour-overlays-outline-hover-layer';
                         const plannedTourOverlaysHoverLayerId = 'gawela-planned-tour-overlays-hover-layer';
                         const plannedTourOverlaysOutlineSelectedLayerId = 'gawela-planned-tour-overlays-outline-selected-layer';
                         const plannedTourOverlaysSelectedLayerId = 'gawela-planned-tour-overlays-selected-layer';
                         let plannedTourOverlaySelectedId = 0;
                         let plannedTourOverlayHoveredId = 0;
                         let plannedOverlayClickBound = false;

                         const setTourHoverTooltip = (label, point) => {
                           if (!tourHoverTooltipEl) return;
                           const text = (label || '').toString().trim();
                           if (!text || !point || !Number.isFinite(point.x) || !Number.isFinite(point.y)) {
                             tourHoverTooltipEl.classList.remove('visible');
                             tourHoverTooltipEl.setAttribute('aria-hidden', 'true');
                             return;
                           }

                           tourHoverTooltipEl.textContent = text;
                           tourHoverTooltipEl.style.left = `${point.x}px`;
                           tourHoverTooltipEl.style.top = `${point.y}px`;
                           tourHoverTooltipEl.classList.add('visible');
                           tourHoverTooltipEl.setAttribute('aria-hidden', 'false');
                         };

                         const ensurePlannedTourOverlayLayers = () => {
                           if (!map.getSource(plannedTourOverlaysSourceId)) {
                             map.addSource(plannedTourOverlaysSourceId, {
                               type: 'geojson',
                               data: { type: 'FeatureCollection', features: [] }
                             });
                           }

                           if (!map.getLayer(plannedTourOverlaysHitLayerId)) {
                             map.addLayer({
                               id: plannedTourOverlaysHitLayerId,
                               type: 'line',
                               source: plannedTourOverlaysSourceId,
                               layout: {
                                 'line-cap': 'round',
                                 'line-join': 'round'
                               },
                               paint: {
                                 'line-color': '#000000',
                                 'line-width': 18,
                                 'line-opacity': 0.01
                               }
                             });
                           }

                           if (!map.getLayer(plannedTourOverlaysOutlineBaseLayerId)) {
                             map.addLayer({
                               id: plannedTourOverlaysOutlineBaseLayerId,
                               type: 'line',
                               source: plannedTourOverlaysSourceId,
                               layout: {
                                 'line-cap': 'round',
                                 'line-join': 'round'
                               },
                               paint: {
                                 'line-color': ['coalesce', ['get', 'outlineColor'], 'rgba(0,0,0,0)'],
                                 'line-width': 9,
                                 'line-opacity': 0.82
                               }
                             });
                           }

                           if (!map.getLayer(plannedTourOverlaysBaseLayerId)) {
                             map.addLayer({
                               id: plannedTourOverlaysBaseLayerId,
                               type: 'line',
                               source: plannedTourOverlaysSourceId,
                               layout: {
                                 'line-cap': 'round',
                                 'line-join': 'round'
                               },
                               paint: {
                                 'line-color': ['coalesce', ['get', 'color'], '#64748b'],
                                 'line-width': 5,
                                 'line-opacity': 0.78,
                                 'line-dasharray': [2, 2]
                               }
                             });
                           }

                           if (!map.getLayer(plannedTourOverlaysOutlineHoverLayerId)) {
                             map.addLayer({
                               id: plannedTourOverlaysOutlineHoverLayerId,
                               type: 'line',
                               source: plannedTourOverlaysSourceId,
                               filter: ['==', ['get', 'id'], -1],
                               layout: {
                                 'line-cap': 'round',
                                 'line-join': 'round'
                               },
                               paint: {
                                 'line-color': ['coalesce', ['get', 'outlineColor'], 'rgba(0,0,0,0)'],
                                 'line-width': 10,
                                 'line-opacity': 0.96
                               }
                             });
                           }

                           if (!map.getLayer(plannedTourOverlaysHoverLayerId)) {
                             map.addLayer({
                               id: plannedTourOverlaysHoverLayerId,
                               type: 'line',
                               source: plannedTourOverlaysSourceId,
                               filter: ['==', ['get', 'id'], -1],
                               layout: {
                                 'line-cap': 'round',
                                 'line-join': 'round'
                               },
                               paint: {
                                 'line-color': ['coalesce', ['get', 'color'], '#2563eb'],
                                 'line-width': 5,
                                 'line-opacity': 0.95,
                                 'line-dasharray': [2, 2]
                               }
                             });
                           }

                           if (!map.getLayer(plannedTourOverlaysOutlineSelectedLayerId)) {
                             map.addLayer({
                               id: plannedTourOverlaysOutlineSelectedLayerId,
                               type: 'line',
                               source: plannedTourOverlaysSourceId,
                               filter: ['==', ['get', 'id'], -1],
                               layout: {
                                 'line-cap': 'round',
                                 'line-join': 'round'
                               },
                               paint: {
                                 'line-color': ['coalesce', ['get', 'outlineColor'], 'rgba(0,0,0,0)'],
                                 'line-width': 10,
                                 'line-opacity': 1.0
                               }
                             });
                           }

                           if (!map.getLayer(plannedTourOverlaysSelectedLayerId)) {
                             map.addLayer({
                               id: plannedTourOverlaysSelectedLayerId,
                               type: 'line',
                               source: plannedTourOverlaysSourceId,
                               filter: ['==', ['get', 'id'], -1],
                               layout: {
                                 'line-cap': 'round',
                                 'line-join': 'round'
                               },
                               paint: {
                                 'line-color': '#2563eb',
                                 'line-width': 5,
                                 'line-opacity': 1.0
                               }
                             });
                           }

                           if (!plannedOverlayClickBound) {
                             map.on('mousemove', plannedTourOverlaysHitLayerId, (evt) => {
                               const feature = evt && evt.features && evt.features[0];
                               const idRaw = feature && feature.properties ? feature.properties.id : null;
                               const labelRaw = feature && feature.properties ? feature.properties.label : null;
                               const id = Number(idRaw);
                               plannedTourOverlayHoveredId = Number.isFinite(id) && id > 0 ? id : 0;
                               applyPlannedTourOverlayHighlight();
                               setTourHoverTooltip(labelRaw, evt && evt.point ? evt.point : null);
                             });
                             map.on('mouseleave', plannedTourOverlaysHitLayerId, () => {
                               plannedTourOverlayHoveredId = 0;
                               applyPlannedTourOverlayHighlight();
                               setTourHoverTooltip('', null);
                               map.getCanvas().style.cursor = '';
                             });

                             map.on('click', plannedTourOverlaysHitLayerId, (evt) => {
                               if (evt && evt.point && selectRouteStopNearPoint(evt.point)) {
                                 return;
                               }
                               const feature = evt && evt.features && evt.features[0];
                               const idRaw = feature && feature.properties ? feature.properties.id : null;
                               const id = Number(idRaw);
                               if (window.chrome && window.chrome.webview && Number.isFinite(id) && id > 0) {
                                 window.chrome.webview.postMessage(`plannedTourSelect:${id}`);
                               }
                             });
                             map.on('mouseenter', plannedTourOverlaysHitLayerId, () => { map.getCanvas().style.cursor = 'pointer'; });
                             plannedOverlayClickBound = true;
                           }
                         };

                         const applyPlannedTourOverlayHighlight = () => {
                           if (!map.getLayer(plannedTourOverlaysOutlineBaseLayerId) ||
                               !map.getLayer(plannedTourOverlaysOutlineHoverLayerId) ||
                               !map.getLayer(plannedTourOverlaysOutlineSelectedLayerId) ||
                               !map.getLayer(plannedTourOverlaysBaseLayerId) ||
                               !map.getLayer(plannedTourOverlaysHoverLayerId) ||
                               !map.getLayer(plannedTourOverlaysSelectedLayerId)) {
                             return;
                           }

                           const hoveredId = Number(plannedTourOverlayHoveredId);
                           const activeId = Number(plannedTourOverlaySelectedId);
                           const hasHover = Number.isFinite(hoveredId) && hoveredId > 0;

                           map.setPaintProperty(plannedTourOverlaysOutlineBaseLayerId, 'line-opacity', hasHover ? 0.22 : 0.82);
                           map.setPaintProperty(plannedTourOverlaysBaseLayerId, 'line-opacity', hasHover ? 0.22 : 0.78);
                           if (hasHover) {
                             map.setFilter(plannedTourOverlaysOutlineHoverLayerId, ['==', ['get', 'id'], hoveredId]);
                             map.setFilter(plannedTourOverlaysHoverLayerId, ['==', ['get', 'id'], hoveredId]);
                           } else {
                             map.setFilter(plannedTourOverlaysOutlineHoverLayerId, ['==', ['get', 'id'], -1]);
                             map.setFilter(plannedTourOverlaysHoverLayerId, ['==', ['get', 'id'], -1]);
                           }

                           if (Number.isFinite(activeId) && activeId > 0) {
                             map.setFilter(plannedTourOverlaysOutlineSelectedLayerId, ['==', ['get', 'id'], activeId]);
                             map.setFilter(plannedTourOverlaysSelectedLayerId, ['==', ['get', 'id'], activeId]);
                           } else {
                             map.setFilter(plannedTourOverlaysOutlineSelectedLayerId, ['==', ['get', 'id'], -1]);
                             map.setFilter(plannedTourOverlaysSelectedLayerId, ['==', ['get', 'id'], -1]);
                           }

                           // Keep the selected tour clearly blue on every base map. Satellite
                           // imagery uses a lighter blue for additional contrast.
                           map.setPaintProperty(
                             plannedTourOverlaysSelectedLayerId,
                             'line-color',
                             mapState.style === 'satellite'
                               ? '#7DD3FC'
                               : '#2563EB');
                         };

                         const applyPoiVisibility = () => {
                           const style = map.getStyle();
                           if (!style || !Array.isArray(style.layers)) {
                             return;
                           }

                           const isPoiLayer = (layer) => {
                             if (!layer) return false;
                             const layout = layer.layout || {};

                             // In vector styles, POI icons are usually symbol layers with icon-image.
                             if (Object.prototype.hasOwnProperty.call(layout, 'icon-image')) {
                               return true;
                             }

                             // Fallback for style variants that encode POI in layer ids only.
                             const id = (layer.id || '').toLowerCase();
                             return id.includes('poi') ||
                               id.includes('parking') ||
                               id.includes('fuel') ||
                               id.includes('restaurant') ||
                               id.includes('hotel') ||
                               id.includes('shop');
                           };

                           style.layers.forEach(layer => {
                             if (!layer || !layer.id) return;
                             if (layer.id.startsWith('gawela-')) return;
                             if (layer.type !== 'symbol') return;

                             const visible = isPoiLayer(layer)
                               ? mapState.showPoi
                               : mapState.showRoadLabels;

                             try {
                               map.setLayoutProperty(layer.id, 'visibility', visible ? 'visible' : 'none');
                             } catch (_) {
                               // ignore style-specific layers that cannot be toggled
                             }
                           });
                         };

                         const updateStyleButtonSelection = () => {
                           document.querySelectorAll('.style-btn').forEach(el => {
                             const match = el.getAttribute('data-style') === mapState.style;
                             el.classList.toggle('active', !!match);
                           });
                         };

                         const updateQuickMapStyleSelection = () => {
                           const satelliteActive = mapState.style === 'satellite';
                           document.querySelectorAll('[data-quick-map-style]').forEach(button => {
                             const isSatelliteButton = button.getAttribute('data-quick-map-style') === 'satellite';
                             button.classList.toggle('active', isSatelliteButton === satelliteActive);
                           });
                         };

                         const initQuickMapStyleSwitch = () => {
                           document.querySelectorAll('[data-quick-map-style]').forEach(button => {
                             button.addEventListener('click', () => {
                               const requested = button.getAttribute('data-quick-map-style');
                               if (!requested || requested === mapState.style) return;
                               mapState.style = requested;
                               updateQuickMapStyleSelection();
                               updateStyleButtonSelection();
                               applyBaseStyle();
                               applyTrafficLayers();
                               postMapOptions();
                             });
                           });
                           updateQuickMapStyleSelection();
                         };

                         const initOptionsOverlay = () => {
                           const overlay = document.getElementById('mapOptionsOverlay');
                           const toggleBtn = document.getElementById('mapOptionsToggle');
                           const closeBtn = document.getElementById('mapOptionsClose');
                           const trafficFlowToggle = document.getElementById('toggleTrafficFlow');
                           const trafficIncidentsToggle = document.getElementById('toggleTrafficIncidents');
                           const roadLabelsToggle = document.getElementById('toggleRoadLabels');
                           const poiToggle = document.getElementById('togglePoi');
                           const vehicleDimensionsToggle = document.getElementById('toggleVehicleDimensions');
                           const vehicleWeightRestrictionsToggle = document.getElementById('toggleVehicleWeightRestrictions');
                           const departAtTrafficToggle = document.getElementById('toggleDepartAtTraffic');
                           const avoidFerriesToggle = document.getElementById('toggleAvoidFerries');
                           const pinInfoCardScaleInput = document.getElementById('pinInfoCardScale');
                           const pinInfoCardScaleValue = document.getElementById('pinInfoCardScaleValue');

                           if (!overlay || !toggleBtn || !closeBtn || !trafficFlowToggle || !trafficIncidentsToggle || !roadLabelsToggle || !poiToggle || !vehicleDimensionsToggle || !vehicleWeightRestrictionsToggle || !departAtTrafficToggle || !avoidFerriesToggle || !pinInfoCardScaleInput || !pinInfoCardScaleValue) {
                             return;
                           }

                           const formatScalePercent = (scale) => `${Math.round(scale * 100)}%`;
                           const clampPinInfoCardScale = (value) => {
                             const parsed = Number(value);
                             if (!Number.isFinite(parsed)) return 1;
                             return Math.min(1.8, Math.max(0.7, parsed));
                           };
                           const syncPinInfoCardScaleControl = (scale) => {
                             const clamped = clampPinInfoCardScale(scale);
                             pinInfoCardScaleInput.value = clamped.toFixed(2);
                             pinInfoCardScaleValue.textContent = formatScalePercent(clamped);
                           };
                           const postPinInfoCardScale = (scale) => {
                             if (!(window.chrome && window.chrome.webview)) {
                               return;
                             }

                             window.chrome.webview.postMessage(`pinInfoCardScale:${clampPinInfoCardScale(scale).toFixed(2)}`);
                           };

                           const syncRoutingOptionToggles = () => {
                             vehicleDimensionsToggle.checked = mapState.useVehicleDimensions;
                             vehicleWeightRestrictionsToggle.checked = mapState.useVehicleWeightRestrictions;
                           };

                           const openOverlay = () => {
                             overlay.classList.add('open');
                             overlay.setAttribute('aria-hidden', 'false');
                             toggleBtn.classList.add('hidden');
                           };

                           const closeOverlay = () => {
                             overlay.classList.remove('open');
                             overlay.setAttribute('aria-hidden', 'true');
                             toggleBtn.classList.remove('hidden');
                           };

                           toggleBtn.addEventListener('click', openOverlay);
                           closeBtn.addEventListener('click', closeOverlay);

                           trafficFlowToggle.checked = mapState.trafficFlow;
                           trafficIncidentsToggle.checked = mapState.trafficIncidents;
                           roadLabelsToggle.checked = mapState.showRoadLabels;
                           poiToggle.checked = mapState.showPoi;
                           syncRoutingOptionToggles();
                           departAtTrafficToggle.checked = mapState.useDepartAtTraffic;
                           avoidFerriesToggle.checked = mapState.avoidFerries;
                           syncPinInfoCardScaleControl(initialPinInfoCardScale);

                           window.gawelaSetVehicleRoutingOptions = function(useDimensions, useWeightRestrictions) {
                             mapState.useVehicleDimensions = !!useDimensions;
                             mapState.useVehicleWeightRestrictions = !!useWeightRestrictions;
                             syncRoutingOptionToggles();
                           };

                           window.gawelaSetMapOptionsPinInfoCardScale = function(scale) {
                             syncPinInfoCardScaleControl(scale);
                           };

                           trafficFlowToggle.addEventListener('change', () => {
                             retryTrafficLayer('flow');
                             mapState.trafficFlow = !!trafficFlowToggle.checked;
                             applyTrafficLayers();
                             postMapOptions();
                           });

                           trafficIncidentsToggle.addEventListener('change', () => {
                             retryTrafficLayer('incidents');
                             mapState.trafficIncidents = !!trafficIncidentsToggle.checked;
                             applyTrafficLayers();
                             postMapOptions();
                           });

                           roadLabelsToggle.addEventListener('change', () => {
                             mapState.showRoadLabels = !!roadLabelsToggle.checked;
                             applyPoiVisibility();
                             applyTrafficLayers();
                             postMapOptions();
                           });

                           poiToggle.addEventListener('change', () => {
                             mapState.showPoi = !!poiToggle.checked;
                             applyPoiVisibility();
                             applyTrafficLayers();
                             postMapOptions();
                           });

                           vehicleDimensionsToggle.addEventListener('change', () => {
                             mapState.useVehicleDimensions = !!vehicleDimensionsToggle.checked;
                             postMapOptions();
                           });

                           vehicleWeightRestrictionsToggle.addEventListener('change', () => {
                             mapState.useVehicleWeightRestrictions = !!vehicleWeightRestrictionsToggle.checked;
                             postMapOptions();
                           });

                           departAtTrafficToggle.addEventListener('change', () => {
                             mapState.useDepartAtTraffic = !!departAtTrafficToggle.checked;
                             postMapOptions();
                           });
                           avoidFerriesToggle.addEventListener('change', () => {
                             mapState.avoidFerries = !!avoidFerriesToggle.checked;
                             postMapOptions();
                           });

                           pinInfoCardScaleInput.addEventListener('input', () => {
                             const scale = clampPinInfoCardScale(pinInfoCardScaleInput.value);
                             pinInfoCardScaleValue.textContent = formatScalePercent(scale);
                             if (typeof window.gawelaSetPopupSizeMultiplier === 'function') {
                               window.gawelaSetPopupSizeMultiplier(scale);
                             }
                             postPinInfoCardScale(scale);
                           });

                           pinInfoCardScaleInput.addEventListener('dblclick', () => {
                             syncPinInfoCardScaleControl(1);
                             if (typeof window.gawelaSetPopupSizeMultiplier === 'function') {
                               window.gawelaSetPopupSizeMultiplier(1);
                             }
                             postPinInfoCardScale(1);
                           });

                           document.querySelectorAll('.style-btn').forEach(btn => {
                             btn.addEventListener('click', () => {
                               const requested = btn.getAttribute('data-style');
                               if (!requested || requested === mapState.style) return;
                               mapState.style = requested;
                               updateStyleButtonSelection();
                               updateQuickMapStyleSelection();
                               applyBaseStyle();
                               applyTrafficLayers();
                               postMapOptions();
                             });
                           });

                           updateStyleButtonSelection();
                         };

                         map.once('load', () => {
                           applyPoiVisibility();
                           applyTrafficLayers();
                           initOptionsOverlay();
                           initQuickMapStyleSwitch();
                           ensureRouteStopCanvasClickBinding();
                           setStatus('TomTom Karte aktiv');
                           postDiag(true, `Karte aktiv (TomTom SDK: ${loadedJs}, CSS: ${loadedCss})`);
                         });

                         map.on('styledata', () => {
                          applyPoiVisibility();
                          applyTrafficLayers();
                          schedulePopupScaleRecompute();
                          scheduleMarkerFanOutRecompute();
                          if (window.__gawelaLastRoutePayload) {
                            const last = window.__gawelaLastRoutePayload;
                            // styledata also fires for source updates. Restore style layers without
                            // destroying markers and their currently open cards.
                            const path = last.geometryPoints.map(toMapCoordinate).filter(p => Array.isArray(p));
                            ensureRouteLayer(path, last.routeColor);
                            renderTrafficRouteSegments(path, last.trafficSegments);
                            ensureRouteLayersOnTop();
                           }
                          if (window.__gawelaLastPlannedTourOverlays) {
                            window.gawelaSetPlannedTourOverlays(window.__gawelaLastPlannedTourOverlays);
                          }
                          });
                         map.on('zoom', schedulePopupScaleRecompute);
                         map.on('zoomend', schedulePopupScaleRecompute);
                         map.on('zoomend', scheduleMarkerFanOutRecompute);
                         map.on('moveend', scheduleMarkerFanOutRecompute);
                         map.on('resize', scheduleMarkerFanOutRecompute);
                         map.on('load', schedulePopupScaleRecompute);
                         map.on('load', scheduleMarkerFanOutRecompute);
                         map.getContainer().addEventListener('pointermove', handleOverlapPointerMove, true);
                         map.getContainer().addEventListener('mouseleave', () => {
                           clearOverlapHoverReset();
                           setHoveredOverlapGroupKey('');
                         });

                         const describeMapError = (e) => {
                           const redact = value => String(value).replace(/([?&](?:key|apiKey|token|access_token)=)[^&#\s]*/gi, '$1[entfernt]');
                           const error = e && e.error;
                           const parts = [];
                           const add = (label, value) => {
                             if (value !== undefined && value !== null && String(value).trim()) parts.push(label + redact(value));
                           };
                           add('', typeof error === 'string' ? error : error && error.message);
                           if (!parts.length) add('', e && e.message);
                           add('Typ: ', error && error.name);
                           add('HTTP: ', (error && (error.status || error.statusCode)) || (e && e.status));
                           add('Quelle: ', e && e.sourceId);
                           add('URL: ', (error && error.url) || (e && e.url));
                           if (!parts.length) parts.push('Kartenmodul meldet einen Fehler ohne Beschreibung');
                           return parts.join(' | ');
                         };
                         const recentMapErrorLogs = new Map();
                         map.on('error', (e) => {
                           const reason = describeMapError(e);
                           // Keep a serializable snapshot: SDK errors may contain circular references.
                           const diagnostic = { time: new Date().toISOString(), reason,
                             stack: e && e.error && e.error.stack ? describeMapError({ error: String(e.error.stack) }) : '' };
                           window.__gawelaLastMapError = diagnostic;
                           const now = Date.now();
                           for (const [key, time] of recentMapErrorLogs) {
                             if (now - time >= 30000) recentMapErrorLogs.delete(key);
                           }
                           if (!recentMapErrorLogs.has(reason)) {
                             if (recentMapErrorLogs.size >= 100) recentMapErrorLogs.delete(recentMapErrorLogs.keys().next().value);
                             recentMapErrorLogs.set(reason, now);
                             console.error('TomTom Kartenereignis', diagnostic);
                             if (window.chrome && window.chrome.webview) {
                               window.chrome.webview.postMessage('maperrorlog:' + JSON.stringify(diagnostic));
                             }
                           }
                           const status = Number((e && e.error && (e.error.status || e.error.statusCode)) || (e && e.status));
                           const url = String((e && e.error && e.error.url) || (e && e.url) || '');
                           const kind = ['flow', 'incidents'].find(k =>
                             (e && e.sourceId === `gawela-traffic-${k}-source`) || url.includes(`/tile/${k}/`));
                           if (kind && [401, 403, 429].includes(status)) {
                             if (blockedTrafficLayers.has(kind)) return;
                             blockedTrafficLayers.add(kind);
                             // Remove outside the SDK's error dispatch; styledata can fire during removal.
                             setTimeout(() => { if (blockedTrafficLayers.has(kind)) removeTrafficLayer(kind); }, 0);
                             const label = kind === 'flow' ? 'Verkehrsfluss' : 'Verkehrsstörungen';
                             trafficErrorMessages.set(kind, `${label} pausiert (HTTP ${status}): Zugriff oder Kontingent prüfen. In Kartenoptionen aus- und einschalten zum Wiederholen.`);
                             setTrafficStatus([...trafficErrorMessages.values()].join(' | '));
                             return;
                           }
                           if (kind) {
                             trafficErrorMessages.set(kind, `${kind === 'flow' ? 'Verkehrsfluss' : 'Verkehrsstörungen'} nicht vollständig verfügbar: ${reason}`);
                             setTrafficStatus([...trafficErrorMessages.values()].join(' | '));
                             return;
                           }
                           setStatus(`Kartenfehler: ${reason}`, true);
                           postDiag(false, `Kartenfehler: ${reason}`);
                         });

                         window.gawelaFocusNewOrders = function(points) {
                           const valid = (Array.isArray(points) ? points : []).filter(point => point && Number.isFinite(point.lat) && Number.isFinite(point.lon) && Math.abs(point.lat) <= 90 && Math.abs(point.lon) <= 180);
                           if (!valid.length) return;
                           const bounds = new ttSdk.LngLatBounds();
                           valid.forEach(point => bounds.extend([point.lon, point.lat]));
                           map.fitBounds(bounds, { padding: 40, maxZoom: 14 });
                         };
                         window.gawelaSetMarkers = function(markers, allowAutoCenter = true) {
                           window.__gawelaLastMarkers = Array.isArray(markers) ? markers : [];
                           clearMarkers(mapMarkers);
                           markerMap = new Map();

                           if (!Array.isArray(markers) || markers.length === 0) {
                             // An initially empty map must not jump when a later XML import adds its first pins.
                             hasAppliedInitialMarkerFit = true;
                             return;
                           }

                           // Initial rendering and later recomputations must use the same
                           // joint layout. Otherwise colocated free and route pins alternate
                           // between two positions and visibly flicker.
                           const resolvedMarkers = resolveVisibleMarkersForLayer('order');
                           // Retain a hidden DOM marker when the route currently owns this
                           // identity. It can be restored by the layout pass if the route is
                           // cleared after this independent order payload has arrived.
                           const renderedOrderIds = new Set(resolvedMarkers.map(marker => String(marker.id || '').trim().toLowerCase()));
                           markers.forEach(marker => {
                             const id = String(marker.id || '').trim().toLowerCase();
                             if (!id || renderedOrderIds.has(id)) return;
                             renderedOrderIds.add(id);
                             resolvedMarkers.push({ ...marker, displayLat: marker.lat, displayLon: marker.lon, __screenClusterHidden: true, __gawelaDuplicateOrderPin: true });
                           });
                           const bounds = new ttSdk.LngLatBounds();
                           let hasBounds = false;

                           resolvedMarkers.forEach(m => {
                             if (!m || typeof m.lat !== 'number' || typeof m.lon !== 'number') return;

                             const popup = new ttSdk.Popup({ offset: 12, anchor: 'bottom', closeOnClick: false, closeButton: false }).setHTML(
                               createScaledPopupHtml(buildPinPopupHtml(m))
                             );
                             const marker = new ttSdk.Marker({ element: buildMarkerElement(m, false), anchor: 'center' })
                               .setLngLat([m.displayLon, m.displayLat])
                               .setPopup(popup)
                               .addTo(map);
                             marker.__gawelaOrderId = m.id ? String(m.id) : '';
                             marker.__gawelaDuplicateOrderPin = m.__gawelaDuplicateOrderPin === true;
                             popup.__gawelaOrderId = marker.__gawelaOrderId;
                              const markerEl = marker.getElement();
                              const overlapGroupKey = m && m.__overlapGroupKey ? String(m.__overlapGroupKey) : '';
                              markerEl.dataset.overlapGroupKey = overlapGroupKey;
                              markerEl.style.cursor = 'pointer';
                              markerEl.style.pointerEvents = 'auto';
                              updateMarkerScreenClusterState(marker, m, false);
                              applyMarkerStackOrder(marker, 40, 'gawela-order-marker-layer');
                              markerEl.addEventListener('mouseenter', () => {
                                clearOverlapHoverReset();
                                const currentOverlapGroupKey = markerEl.dataset.overlapGroupKey || '';
                                if (currentOverlapGroupKey) {
                                  setHoveredOverlapGroupKey(currentOverlapGroupKey);
                                }
                                openMarkerPopupOnHover(marker);
                                map.getCanvas().style.cursor = 'pointer';
                              });
                              markerEl.addEventListener('mouseleave', () => {
                                scheduleOverlapHoverReset();
                                closeMarkerPopupAfterHover(marker);
                                map.getCanvas().style.cursor = 'grab';
                              });
                             markerEl.addEventListener('contextmenu', evt => {
                               evt.preventDefault();
                               evt.stopPropagation();
                               const point = map.project(marker.getLngLat());
                               openMapContextMenu(point, null, m.id, m.manualLocationRequiresReview === true ? 'review' : m.isLocationManuallySet === true, false, m.isNewXmlImport === true);
                             });
                             markerEl.addEventListener('click', (evt) => {
                               evt.stopPropagation();
                               if (zoomToScreenCluster(marker)) return;
                               if (window.chrome && window.chrome.webview && m.id) {
                                 dismissedOrderPopupIds.delete(String(m.id));
                                 stickyPopupOrderId = String(m.id);
                                 if (typeof popup.isOpen !== 'function' || !popup.isOpen()) popup.addTo(map);
                                 scalePopupElement(popup);
                                 enableOrderPopupInteraction(popup);
                                 bringOrderPopupToFront(popup);
                                 window.chrome.webview.postMessage(String(m.id));
                               }
                             });

                             if (m.__screenClusterHidden !== true && !dismissedOrderPopupIds.has(String(m.id || '')) && (routePopupVisible || (m.id && stickyPopupOrderId && String(m.id) === stickyPopupOrderId))) {
                               if (typeof popup.isOpen !== 'function' || !popup.isOpen()) popup.addTo(map);
                               scalePopupElement(popup);
                               enableOrderPopupInteraction(popup);
                               if (m.id && stickyPopupOrderId && String(m.id) === stickyPopupOrderId) {
                                 bringOrderPopupToFront(popup);
                               }
                             }

                             markerMap.set(m.id, marker);
                             mapMarkers.push(marker);
                             bounds.extend([m.displayLon, m.displayLat]);
                             hasBounds = true;
                           });

                           if (hasBounds && !hasAppliedInitialMarkerFit) {
                             if (allowAutoCenter) map.fitBounds(bounds, { padding: 24, maxZoom: 14 });
                             hasAppliedInitialMarkerFit = true;
                           }
                           scheduleMarkerFanOutRecompute();
                         };

                         const fleetTrackSourceId = 'gawela-fleet-track-source';
                         const fleetTrackLayerId = 'gawela-fleet-track-layer';
                         const fleetTrackOutlineLayerId = 'gawela-fleet-track-outline-layer';
                         const ensureFleetTrackLayersOnTop = () => {
                           try {
                             [fleetTrackOutlineLayerId, fleetTrackLayerId].forEach(id => {
                               if (map.getLayer(id)) map.moveLayer(id);
                             });
                           } catch (_) {
                             // A style change can briefly invalidate layer ordering; the next map update retries it.
                           }
                         };
                         const ensureFleetTrackSourceAndLayers = () => {
                           if (!map.getSource(fleetTrackSourceId)) {
                             map.addSource(fleetTrackSourceId, { type: 'geojson', data: { type: 'FeatureCollection', features: [] } });
                           }
                           if (!map.getLayer(fleetTrackOutlineLayerId)) {
                             map.addLayer({ id: fleetTrackOutlineLayerId, type: 'line', source: fleetTrackSourceId, layout: { visibility: 'none' }, paint: { 'line-color': '#ffffff', 'line-width': 9, 'line-opacity': .96 } });
                           }
                           if (!map.getLayer(fleetTrackLayerId)) {
                             map.addLayer({ id: fleetTrackLayerId, type: 'line', source: fleetTrackSourceId, layout: { visibility: 'none' }, paint: { 'line-color': ['case', ['boolean', ['feature-state', 'hover'], false], '#84cc16', '#65a30d'], 'line-width': ['case', ['boolean', ['feature-state', 'hover'], false], 7, 5], 'line-opacity': .98 } });
                           }
                         };
                         let fleetTrackHoverPopup = null;
                         let fleetTrackHoveredSegmentId = null;
                         let fleetTrackHoverHandlers = null;
                         let fleetPauseMarkers = [];
                         const clearFleetPauseMarkers = () => { fleetPauseMarkers.forEach(marker => marker.remove()); fleetPauseMarkers = []; };
                         const removeFleetTrackHoverHandlers = () => {
                           if (!fleetTrackHoverHandlers) return;
                           map.off('mouseenter', fleetTrackLayerId, fleetTrackHoverHandlers.enter);
                           map.off('mousemove', fleetTrackLayerId, fleetTrackHoverHandlers.move);
                           map.off('mouseleave', fleetTrackLayerId, fleetTrackHoverHandlers.leave);
                           fleetTrackHoverHandlers = null;
                         };
                         const clearFleetTrackHover = () => {
                           if (fleetTrackHoveredSegmentId !== null && map.getSource(fleetTrackSourceId)) {
                             map.setFeatureState({ source: fleetTrackSourceId, id: fleetTrackHoveredSegmentId }, { hover: false });
                           }
                           fleetTrackHoveredSegmentId = null;
                           if (fleetTrackHoverPopup) fleetTrackHoverPopup.remove();
                         };
                         const formatFleetTrackSegmentPopup = properties => {
                           const start = escapeHtml(String(properties && properties.startTime || ''));
                           const end = escapeHtml(String(properties && properties.endTime || ''));
                           const speed = Number(properties && properties.speed);
                           const speedText = Number.isFinite(speed) ? `${Math.round(speed)} km/h` : 'Geschwindigkeit nicht verfügbar';
                           const timeText = `${start}${end && end !== start ? ` – ${end}` : ''}` || 'Zeitpunkt nicht verfügbar';
                           return `<div class='gawela-fleet-popup'><div class='gawela-fleet-popup-header'><div class='gawela-fleet-popup-name'>Gefahrener Abschnitt</div><div class='gawela-fleet-popup-driver'>${timeText}</div></div><div class='gawela-fleet-popup-section'><div class='gawela-fleet-popup-line'><span class='gawela-fleet-popup-label'>Geschwindigkeit:</span> ${speedText}</div></div></div><div class='gawela-fleet-popup-tail-wrap'><div class='gawela-fleet-popup-tail'></div></div>`;
                         };
                         window.gawelaSetFleetTrackAvailability = function(hasCandidates) {
                           if (!fleetTracksToggleEl || !fleetTrackVehicleEl) return;
                           fleetTracksToggleEl.classList.toggle('visible', hasCandidates);
                           if (!hasCandidates && fleetTracksOverlayEl?.classList.contains('open')) {
                             ++fleetTrackProbeId;
                             setFleetTracksOverlayOpen(false);
                           }
                         };
                         window.gawelaSetFleetTrack = function(points, meta, pauses) {
                           const validPoints = Array.isArray(points) ? points.filter(p => p && Number.isFinite(Number(p.lat)) && Number.isFinite(Number(p.lon))) : [];
                           const path = validPoints.map(p => [Number(p.lon), Number(p.lat)]);
                           if (fleetTrackLoadEl) fleetTrackLoadEl.textContent = path.length > 1 ? 'Verlauf aktualisieren' : 'Verlauf laden';
                           removeFleetTrackHoverHandlers();
                           clearFleetTrackHover();
                           clearFleetPauseMarkers();
                           const features = path.length > 1
                             ? validPoints.slice(1).map((point, index) => ({
                               type: 'Feature', id: index,
                               properties: { startTime: validPoints[index].time || '', endTime: point.time || '', speed: point.speed, course: point.course },
                               geometry: { type: 'LineString', coordinates: [path[index], path[index + 1]] }
                             }))
                             : [];
                           ensureFleetTrackSourceAndLayers();
                           const fleetTrackSource = map.getSource(fleetTrackSourceId);
                           if (fleetTrackSource && typeof fleetTrackSource.setData === 'function') {
                             fleetTrackSource.setData({ type: 'FeatureCollection', features });
                           }
                           const trackVisibility = path.length > 1 ? 'visible' : 'none';
                           map.setLayoutProperty(fleetTrackOutlineLayerId, 'visibility', trackVisibility);
                           map.setLayoutProperty(fleetTrackLayerId, 'visibility', trackVisibility);
                           ensureRouteLayersOnTop();
                           ensureFleetTrackLayersOnTop();
                           if (path.length > 1) {
                             const enter = () => { map.getCanvas().style.cursor = 'pointer'; };
                             const move = event => {
                               const feature = event && event.features && event.features[0];
                               if (!feature) return;
                               const id = feature.id;
                               if (fleetTrackHoveredSegmentId !== id) {
                                 clearFleetTrackHover();
                                 fleetTrackHoveredSegmentId = id;
                                 map.setFeatureState({ source: fleetTrackSourceId, id }, { hover: true });
                               }
                               if (!fleetTrackHoverPopup) fleetTrackHoverPopup = new ttSdk.Popup({ closeButton: false, closeOnClick: false, offset: 10 });
                               fleetTrackHoverPopup.setLngLat(event.lngLat).setHTML(formatFleetTrackSegmentPopup(feature.properties)).addTo(map);
                             };
                             const leave = () => { map.getCanvas().style.cursor = 'grab'; clearFleetTrackHover(); };
                             fleetTrackHoverHandlers = { enter, move, leave };
                             map.on('mouseenter', fleetTrackLayerId, enter);
                             map.on('mousemove', fleetTrackLayerId, move);
                             map.on('mouseleave', fleetTrackLayerId, leave);
                           }
                           const validPauses = Array.isArray(pauses) ? pauses.filter(p => p && Number.isFinite(Number(p.lat)) && Number.isFinite(Number(p.lon))) : [];
                           validPauses.forEach(pause => {
                             const markerElement = document.createElement('div');
                             markerElement.style.cssText = `width:30px;height:30px;border-radius:50%;background:${pause.active ? '#dc2626' : '#b45309'};border:3px solid white;box-shadow:0 2px 7px rgba(15,23,42,.45);color:white;font:700 16px Segoe UI Emoji,Segoe UI,sans-serif;display:flex;align-items:center;justify-content:center;cursor:pointer;`;
                             markerElement.textContent = '☕';
                             markerElement.title = pause.active ? 'Pause läuft' : 'Pause';
                             const start = escapeHtml(String(pause.start || 'Zeitpunkt nicht verfügbar'));
                             const end = escapeHtml(String(pause.end || 'läuft aktuell'));
                             const state = pause.active ? 'Pause läuft' : 'Pause beendet';
                             const popup = new ttSdk.Popup({ offset: 18, anchor: 'bottom' }).setHTML(`<div class='gawela-fleet-popup'><header class='gawela-fleet-popup-header'><div class='gawela-fleet-popup-name'>☕ ${state}</div><div class='gawela-fleet-popup-driver'>${start}${end ? ` – ${end}` : ''}</div></header></div><div class='gawela-fleet-popup-tail-wrap'><div class='gawela-fleet-popup-tail'></div></div>`);
                             fleetPauseMarkers.push(new ttSdk.Marker({ element: markerElement, anchor: 'center' }).setLngLat([Number(pause.lon), Number(pause.lat)]).setPopup(popup).addTo(map));
                           });
                         };
                         window.gawelaSetFleetTrackStatus = function(message) {
                           if (!fleetTrackStatusEl) return;
                           const text = String(message || '').trim();
                           fleetTrackStatusEl.replaceChildren();
                           fleetTrackStatusEl.hidden = !text;
                           if (!text) return;

                           const prefix = 'arrival-analysis:';
                           if (!text.startsWith(prefix)) {
                             const messageEl = document.createElement('div');
                             messageEl.className = 'fleet-track-message';
                             messageEl.textContent = text;
                             fleetTrackStatusEl.appendChild(messageEl);
                             return;
                           }

                           const warningMarker = '\nwarning:';
                           const warningIndex = text.indexOf(warningMarker);
                           const json = text.substring(prefix.length, warningIndex >= 0 ? warningIndex : text.length);
                           const warning = warningIndex >= 0 ? text.substring(warningIndex + warningMarker.length).trim() : '';
                           let analysis;
                           try {
                             analysis = JSON.parse(json);
                           } catch {
                             const messageEl = document.createElement('div');
                             messageEl.className = 'fleet-track-message';
                             messageEl.textContent = 'Die Ankunftsanalyse konnte nicht dargestellt werden.';
                             fleetTrackStatusEl.appendChild(messageEl);
                             return;
                           }

                           const summary = document.createElement('div');
                           summary.className = 'arrival-summary';
                           const title = document.createElement('div');
                           title.className = 'arrival-summary-title';
                           title.textContent = 'Ankunftsanalyse';
                           summary.appendChild(title);
                           [['within', analysis.withinCount, 'innerhalb'], ['outside', analysis.outsideCount, 'ausserhalb']].forEach(item => {
                             const badge = document.createElement('span');
                             badge.className = `arrival-count ${item[0]}`;
                             const dot = document.createElement('span');
                             dot.className = 'arrival-count-dot';
                             badge.appendChild(dot);
                             badge.appendChild(document.createTextNode(`${Number(item[1]) || 0} ${item[2]}`));
                             summary.appendChild(badge);
                           });
                           fleetTrackStatusEl.appendChild(summary);

                           const table = document.createElement('table');
                           table.className = 'arrival-table';
                           const head = document.createElement('thead');
                           const headRow = document.createElement('tr');
                           [['Kunde', 'customer'], ['Zeitfenster', 'window'], ['Ankunft', 'actual'], ['Status', 'result']].forEach(column => {
                             const th = document.createElement('th');
                             th.className = column[1];
                             th.textContent = column[0];
                             headRow.appendChild(th);
                           });
                           head.appendChild(headRow);
                           table.appendChild(head);
                           const body = document.createElement('tbody');
                           (Array.isArray(analysis.rows) ? analysis.rows : []).forEach(row => {
                             const tr = document.createElement('tr');
                             const customer = document.createElement('td');
                             customer.className = 'customer';
                             customer.textContent = String(row.name || 'Unbekannter Stopp');
                             customer.title = customer.textContent;
                             const windowCell = document.createElement('td');
                             windowCell.className = 'window';
                             windowCell.textContent = String(row.timeWindow || '–');
                             const actual = document.createElement('td');
                             actual.className = 'actual';
                             actual.textContent = String(row.arrival || '–');
                             const result = document.createElement('td');
                             result.className = 'result';
                             const status = document.createElement('span');
                             const statusClass = ['within', 'outside', 'missing', 'unknown'].includes(row.status) ? row.status : 'unknown';
                             status.className = `arrival-status ${statusClass}`;
                             status.textContent = String(row.statusText || 'Unbekannt');
                             result.appendChild(status);
                             [customer, windowCell, actual, result].forEach(cell => tr.appendChild(cell));
                             body.appendChild(tr);
                           });
                           table.appendChild(body);
                           fleetTrackStatusEl.appendChild(table);

                           if (warning) {
                             const warningEl = document.createElement('div');
                             warningEl.className = 'arrival-warning';
                             warningEl.textContent = warning;
                             fleetTrackStatusEl.appendChild(warningEl);
                           }
                         };

                         window.gawelaSetFleetVehicles = function(vehicles) {
                           clearMarkers(fleetMarkers);
                           if (!Array.isArray(vehicles)) return;
                           vehicles.forEach(v => {
                             if (!v || !Number.isFinite(v.lat) || !Number.isFinite(v.lon) || Math.abs(v.lat) > 90 || Math.abs(v.lon) > 180) return;
                             const el = document.createElement('div');
                             el.style.cssText = 'width:30px;height:30px;border-radius:50%;background:#0f766e;border:3px solid white;box-shadow:0 2px 7px rgba(15,23,42,.45);color:white;font:700 16px Segoe UI,sans-serif;display:flex;align-items:center;justify-content:center;';
                             el.textContent = '🚚';
                             const safe = value => String(value || '').replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;');
                             const popup = new ttSdk.Popup({ offset: 18, anchor: 'bottom' }).setHTML(`<div class='gawela-fleet-popup'><header class='gawela-fleet-popup-header'><div class='gawela-fleet-popup-name'>${safe(v.name)}</div><div class='gawela-fleet-popup-driver'>${safe(v.driver || 'Kein Fahrer')}</div></header><section class='gawela-fleet-popup-section'><div class='gawela-fleet-popup-line'>${safe(v.position || '')}</div><div class='gawela-fleet-popup-line'><a class='gawela-fleet-maps-link' href='https://www.google.com/maps/search/?api=1&amp;query=${v.lat},${v.lon}'>Position in maps öffnen</a></div>${v.orderId ? `<div class='gawela-fleet-popup-line'><span class='gawela-fleet-popup-label'>Auftrag:</span> ${safe(v.orderId)}</div>` : ''}${v.destination ? `<div class='gawela-fleet-popup-line'><span class='gawela-fleet-popup-label'>Ziel:</span> ${safe(v.destination)}</div>` : ''}</section></div><div class='gawela-fleet-popup-tail-wrap'><div class='gawela-fleet-popup-tail'></div></div>`);
                             popup.on('open', () => {
                               const link = popup.getElement()?.querySelector('.gawela-fleet-maps-link');
                               if (!link || link.dataset.mapsBound) return;
                               link.dataset.mapsBound = 'true';
                               link.addEventListener('click', event => {
                                 event.preventDefault();
                                 event.stopPropagation();
                                 window.chrome.webview.postMessage(`openFleetMaps:${v.lat}:${v.lon}`);
                               });
                             });
                             const marker = new ttSdk.Marker({ element: el, anchor: 'center' }).setLngLat([v.lon, v.lat]).setPopup(popup).addTo(map);
                             applyMarkerStackOrder(marker, 60, 'gawela-fleet-marker-layer');
                             fleetMarkers.push(marker);
                           });
                         };

                         window.gawelaSetCompanyMarker = function(company) {
                           clearMarkers(companyMarkers);
                           if (!company || typeof company.lat !== 'number' || typeof company.lon !== 'number') {
                             companyMarkerLocation = null;
                             return;
                           }
                             companyMarkerLocation = {
                               lat: Number(company.lat),
                               lon: Number(company.lon)
                             };
                             const popup = new ttSdk.Popup({ offset: 12, anchor: 'bottom', closeOnClick: false, closeButton: false }).setHTML(
                               createScaledPopupHtml(`<b>${company.name || 'Firma'}</b><br/>${company.address || ''}`)
                             );
                          const marker = new ttSdk.Marker({ element: buildCompanyMarkerElement(), anchor: 'center' })
                            .setLngLat([company.lon, company.lat])
                            .setPopup(popup)
                            .addTo(map);
                          const markerEl = marker.getElement();
                          applyMarkerStackOrder(marker, 5, 'gawela-company-marker-layer');
                          companyMarkers.push(marker);
                        };

                         const toMapCoordinate = (p) => {
                           if (!p) return null;
                           const lat = Number(p.lat);
                           const lon = Number(p.lon);
                           if (!Number.isFinite(lat) || !Number.isFinite(lon)) return null;
                           return [lon, lat];
                         };

                         let highlightedRouteStopId = '';
                         let highlightedRouteMarkerElement = null;

                         // Keep route-stop highlighting as a lightweight visual state on the
                         // existing marker element so selection changes stay cheap even with
                         // many rendered markers.
                         const applyRouteStopHighlight = () => {
                           if (highlightedRouteMarkerElement) {
                             highlightedRouteMarkerElement.classList.remove('gawela-pin-highlighted');
                             highlightedRouteMarkerElement = null;
                           }

                           if (!highlightedRouteStopId) return;

                           const marker = routeMarkerMap.get(highlightedRouteStopId);
                           if (!marker || typeof marker.getElement !== 'function') return;

                           const markerEl = marker.getElement();
                           if (!markerEl) return;

                           markerEl.classList.add('gawela-pin-highlighted');
                           highlightedRouteMarkerElement = markerEl;
                         };

                         let lastHostRoutePayload = '';
                         window.gawelaUpdateRoute = function(routeStops, geometryPoints, routeColor, trafficSegments, allowAutoCenter) {
                           const payload = JSON.stringify([routeStops, geometryPoints, routeColor, trafficSegments]);
                           // Detail-selection notifications are not route changes. Preserve the current
                           // marker/popup DOM; internal layout/style refreshes still call gawelaSetRoute directly.
                           if (allowAutoCenter === false && payload === lastHostRoutePayload) return;
                           window.gawelaSetRoute(routeStops, geometryPoints, routeColor, trafficSegments, allowAutoCenter);
                           lastHostRoutePayload = payload;
                         };
                         window.gawelaSetRoute = function(routeStops, geometryPoints, routeColor, trafficSegments, allowAutoCenter) {
                           window.__gawelaLastRoutePayload = {
                             routeStops: Array.isArray(routeStops) ? routeStops : [],
                             geometryPoints: Array.isArray(geometryPoints) ? geometryPoints : [],
                             routeColor: routeColor || '#2563EB',
                             trafficSegments: Array.isArray(trafficSegments) ? trafficSegments : []
                           };
                           clearMarkers(routeMarkers);
                           routeMarkerMap = new Map();
                           routeStopHitTargets = [];
                           scheduleMarkerFanOutRecompute();

                           if (!Array.isArray(routeStops) || routeStops.length === 0) {
                             ensureRouteLayer([], routeColor);
                             clearTrafficRouteLayers();
                             return;
                           }

                           // Do not connect route pins with temporary straight lines while the
                           // routed street geometry is still loading. The view model supplies an
                           // explicit waypoint geometry itself when a routing provider is unavailable.
                           const path = (Array.isArray(geometryPoints) && geometryPoints.length > 1)
                             ? geometryPoints.map(toMapCoordinate).filter(p => Array.isArray(p))
                             : [];

                           const routeKey = routeStops
                             .map(stop => {
                               if (!stop) return '';
                               const id = (stop.id || '').toString().trim();
                               const lat = Number(stop.lat);
                               const lon = Number(stop.lon);
                               if (!id || !Number.isFinite(lat) || !Number.isFinite(lon)) return id;
                               return `${id}@${lat.toFixed(4)},${lon.toFixed(4)}`;
                             })
                             .join('|');

                           ensureRouteLayer(path, routeColor || '#2563EB');
                           renderTrafficRouteSegments(path, trafficSegments);
                           ensureRouteLayersOnTop();
                           ensureFleetTrackLayersOnTop();

                           if (allowAutoCenter !== false && routeKey && routeKey !== lastAutoCenteredRouteKey) {
                             const bounds = new ttSdk.LngLatBounds();
                             let hasBounds = false;

                             // Center by actual route stops so all planned pins are visible.
                             routeStops.forEach(stop => {
                               if (!stop) return;
                               const lat = Number(stop.lat);
                               const lon = Number(stop.lon);
                               if (!Number.isFinite(lat) || !Number.isFinite(lon)) return;
                               bounds.extend([lon, lat]);
                               hasBounds = true;
                             });

                             if (companyMarkerLocation &&
                                 Number.isFinite(companyMarkerLocation.lat) &&
                                 Number.isFinite(companyMarkerLocation.lon)) {
                               bounds.extend([companyMarkerLocation.lon, companyMarkerLocation.lat]);
                               hasBounds = true;
                             }

                             // Fallback to geometry when stop coordinates are incomplete.
                             if (!hasBounds) {
                               path.forEach(point => {
                                 if (Array.isArray(point) && point.length >= 2) {
                                   bounds.extend(point);
                                   hasBounds = true;
                                 }
                               });
                             }

                             if (hasBounds) {
                               map.fitBounds(bounds, { padding: 64, maxZoom: 15, duration: 420 });
                               lastAutoCenteredRouteKey = routeKey;
                             }
                           }

                           resolveVisibleMarkersForLayer('route').forEach(stop => {
                             if (!stop || typeof stop.lat !== 'number' || typeof stop.lon !== 'number') return;
                              if (stop.id) {
                               routeStopHitTargets.push({
                                 id: stop.id,
                                 lat: stop.displayLat,
                                 lon: stop.displayLon
                               });
                             }

                            const popup = new ttSdk.Popup({ offset: 12, anchor: 'bottom', closeOnClick: false, closeButton: false }).setHTML(
                              createScaledPopupHtml(buildPinPopupHtml(stop))
                            );
                             const marker = new ttSdk.Marker({ element: buildMarkerElement(stop, true), draggable: false, anchor: 'center' })
                               .setLngLat([stop.displayLon, stop.displayLat])
                               .setPopup(popup)
                               .addTo(map);
                             marker.__gawelaOrderId = stop.id ? String(stop.id) : '';
                             popup.__gawelaOrderId = marker.__gawelaOrderId;
                            const markerEl = marker.getElement();
                             markerEl.style.cursor = 'pointer';
                             markerEl.style.pointerEvents = 'auto';
                             updateMarkerScreenClusterState(marker, stop, true);
                             applyMarkerStackOrder(marker, 45, 'gawela-route-marker-layer');
                             markerEl.dataset.overlapGroupKey = stop.__overlapGroupKey;
                             markerEl.addEventListener('mouseenter', () => {
                               clearOverlapHoverReset();
                               setHoveredOverlapGroupKey(markerEl.dataset.overlapGroupKey || '');
                               openMarkerPopupOnHover(marker);
                               map.getCanvas().style.cursor = 'pointer';
                             });
                             markerEl.addEventListener('mouseleave', () => {
                               scheduleOverlapHoverReset();
                               closeMarkerPopupAfterHover(marker);
                               map.getCanvas().style.cursor = 'grab';
                             });
                             markerEl.addEventListener('contextmenu', evt => {
                               evt.preventDefault();
                               evt.stopPropagation();
                               const point = map.project(marker.getLngLat());
                               openMapContextMenu(point, null, stop.id, stop.manualLocationRequiresReview === true ? 'review' : stop.isLocationManuallySet === true);
                             });
                             const selectRouteStopFromMarker = () => {
                              if (zoomToScreenCluster(marker)) return;

                             if (window.chrome && window.chrome.webview && stop.id) {
                                dismissedOrderPopupIds.delete(String(stop.id));
                                stickyPopupOrderId = String(stop.id);
                                // Selection is independent of popup rendering and must reach the WPF host first.
                                window.chrome.webview.postMessage(`routeSelect:${stop.id}`);
                                if (typeof popup.isOpen !== 'function' || !popup.isOpen()) popup.addTo(map);
                                scalePopupElement(popup);
                                enableOrderPopupInteraction(popup);
                                bringOrderPopupToFront(popup);
                                // Use the same message path as normal map pins for reliable details selection.
                                // Use one authoritative selection message for route markers.
                              }
                             };
                             markerEl.dataset.gawelaRouteStopId = String(stop.id);
                             marker.__gawelaSelectRouteStop = selectRouteStopFromMarker;

                             if (!dismissedOrderPopupIds.has(String(stop.id || '')) && (routePopupVisible || (stop.id && stickyPopupOrderId && String(stop.id) === stickyPopupOrderId))) {
                               if (typeof popup.isOpen !== 'function' || !popup.isOpen()) popup.addTo(map);
                               scalePopupElement(popup);
                               enableOrderPopupInteraction(popup);
                               if (stop.id && stickyPopupOrderId && String(stop.id) === stickyPopupOrderId) {
                                 bringOrderPopupToFront(popup);
                               }
                             }

                            routeMarkerMap.set(stop.id, marker);
                            routeMarkers.push(marker);
                          });

                           applyRouteStopHighlight();
                        };

                         window.gawelaHighlightMarker = function(orderId, allowFocus = true) {
                           if (dismissedOrderPopupIds.has(String(orderId || ''))) return;
                           const marker = markerMap.get(orderId);
                           if (!marker || marker.__gawelaDuplicateOrderPin) return;
                           if (allowFocus) map.easeTo({ center: marker.getLngLat(), duration: 350 });
                           const popup = marker.getPopup();
                           if (popup) {
                             if (typeof popup.isOpen !== 'function' || !popup.isOpen()) popup.addTo(map);
                             scalePopupElement(popup);
                             enableOrderPopupInteraction(popup);
                             bringOrderPopupToFront(popup);
                           }
                         };

                         window.gawelaHighlightRouteStop = function(orderId, allowFocus = true) {
                           const previousId = highlightedRouteStopId;
                           highlightedRouteStopId = (orderId || '').toString().trim();
                           if (previousId && previousId !== highlightedRouteStopId) {
                             const previousMarker = routeMarkerMap.get(previousId);
                             const previousPopup = previousMarker && previousMarker.getPopup();
                             if (previousPopup) previousPopup.remove();
                             if (stickyPopupOrderId === previousId) stickyPopupOrderId = '';
                           }
                           if (previousId !== highlightedRouteStopId) dismissedOrderPopupIds.delete(highlightedRouteStopId);
                           applyRouteStopHighlight();
                           const marker = routeMarkerMap.get(highlightedRouteStopId);
                           if (!marker) return;
                           if (allowFocus) map.easeTo({ center: marker.getLngLat(), duration: 350 });
                           const popup = marker.getPopup();
                           if (popup && !dismissedOrderPopupIds.has(highlightedRouteStopId)) {
                             if (typeof popup.isOpen !== 'function' || !popup.isOpen()) popup.addTo(map);
                             scalePopupElement(popup);
                             enableOrderPopupInteraction(popup);
                             bringOrderPopupToFront(popup);
                           }
                         };

                         window.gawelaSetRouteInfo = function(text) {
                           const t = (text || '').toString().trim();
                           const isError = /fehler|fehlgeschlagen|nicht verfügbar/i.test(t);
                           setStatus(t.length > 0 ? t : 'TomTom Karte aktiv', isError);
                         };

                         window.gawelaSetStickyPopupOrderId = function(orderId) {
                           const normalized = (orderId || '').toString().trim();
                           const previousId = stickyPopupOrderId;
                           stickyPopupOrderId = normalized;
                           if (previousId && previousId !== normalized) {
                             [markerMap.get(previousId), routeMarkerMap.get(previousId)].forEach(marker => {
                               const popup = marker && marker.getPopup();
                               if (popup) popup.remove();
                             });
                           }
                           if (routePopupVisible) {
                             return;
                           }

                           mapMarkers.forEach(m => {
                             if (normalized && String(m.__gawelaOrderId || '') === normalized) return;
                             const p = m.getPopup();
                             if (p) p.remove();
                           });
                           routeMarkers.forEach(m => {
                             if (normalized && String(m.__gawelaOrderId || '') === normalized) return;
                             const p = m.getPopup();
                             if (p) p.remove();
                           });
                         };

                         window.gawelaClearTempSearchMarker = function() {
                           if (tempSearchMarker) {
                             tempSearchMarker.remove();
                             tempSearchMarker = null;
                           }
                         };

                         window.gawelaSetTempSearchMarker = function(item) {
                           if (!item || typeof item.lat !== 'number' || typeof item.lon !== 'number') {
                             window.gawelaClearTempSearchMarker();
                             return;
                           }

                           const lat = Number(item.lat);
                           const lon = Number(item.lon);
                           if (!Number.isFinite(lat) || !Number.isFinite(lon)) {
                             window.gawelaClearTempSearchMarker();
                             return;
                           }

                           if (tempSearchMarker) {
                             tempSearchMarker.remove();
                             tempSearchMarker = null;
                           }

                           const pinEl = document.createElement('div');
                           pinEl.style.width = '16px';
                           pinEl.style.height = '16px';
                           pinEl.style.borderRadius = '9999px';
                           pinEl.style.background = '#DC2626';
                           pinEl.style.border = '2px solid #FFFFFF';
                           pinEl.style.boxShadow = '0 2px 8px rgba(0,0,0,0.28)';
                           pinEl.style.pointerEvents = 'auto';
                           tempSearchMarker = new ttSdk.Marker({ element: pinEl, anchor: 'center' })
                             .setLngLat([lon, lat])
                             .addTo(map);
                           pinEl.addEventListener('mouseenter', () => {
                             pinEl.style.cursor = 'pointer';
                             map.getCanvas().style.cursor = 'pointer';
                           });
                           pinEl.addEventListener('mouseleave', () => {
                             pinEl.style.cursor = 'default';
                             map.getCanvas().style.cursor = 'grab';
                           });
                           pinEl.addEventListener('contextmenu', event => {
                             event.preventDefault();
                             event.stopPropagation();
                             const coordinates = { lat, lon };
                             openMapContextMenu(map.project([lon, lat]), coordinates, '', false, true);
                           });
                           if (item.focus === true) {
                             map.easeTo({ center: [lon, lat], zoom: Math.max(map.getZoom(), 13), duration: 420 });
                           }
                         };

                         window.gawelaAddToRoute = function(orderId) {
                           if (window.chrome && window.chrome.webview) {
                             window.chrome.webview.postMessage(`add:${orderId}`);
                           }
                         };

                         window.gawelaSetPlannedTourOverlays = function(overlays) {
                           window.__gawelaLastPlannedTourOverlays = Array.isArray(overlays) ? overlays : [];
                           ensurePlannedTourOverlayLayers();
                           clearMarkers(plannedTourManualStopMarkers);
                           (Array.isArray(overlays) ? overlays : []).forEach(o => {
                             (Array.isArray(o.manualStops) ? o.manualStops : []).forEach(stop => {
                               const coordinate = toMapCoordinate(stop);
                               if (!Array.isArray(coordinate)) return;
                               const element = buildMarkerElement({ color: '#374151', shape: 'circle' }, false);
                               element.addEventListener('click', evt => {
                                 evt.stopPropagation();
                                 if (window.chrome && window.chrome.webview) {
                                   window.chrome.webview.postMessage(`plannedTourSelect:${o.id}`);
                                 }
                               });
                               plannedTourManualStopMarkers.push(new ttSdk.Marker({ element, anchor: 'center' })
                                 .setLngLat(coordinate).addTo(map));
                             });
                           });
                           const features = (Array.isArray(overlays) ? overlays : [])
                             .map(o => {
                               const id = Number(o && o.id);
                               const path = (o && Array.isArray(o.path)) ? o.path.map(toMapCoordinate).filter(p => Array.isArray(p)) : [];
                               if (!Number.isFinite(id) || id <= 0 || path.length < 2) return null;
                                return {
                                  type: 'Feature',
                                  geometry: { type: 'LineString', coordinates: path },
                                  properties: {
                                    id,
                                    label: (o && o.label ? String(o.label) : ''),
                                    color: (o && o.color ? String(o.color) : '#64748b'),
                                    outlineColor: (o && o.outlineColor ? String(o.outlineColor) : 'rgba(0,0,0,0)')
                                  }
                                };
                             })
                             .filter(f => !!f);

                           const source = map.getSource(plannedTourOverlaysSourceId);
                           if (source && typeof source.setData === 'function') {
                             source.setData({ type: 'FeatureCollection', features });
                           }

                           applyPlannedTourOverlayHighlight();
                           ensureRouteLayersOnTop();
                         };

                         window.gawelaHighlightPlannedTourOverlay = function(tourId) {
                           const parsed = Number(tourId);
                           plannedTourOverlaySelectedId = Number.isFinite(parsed) && parsed > 0 ? parsed : 0;
                           applyPlannedTourOverlayHighlight();
                         };

                         window.gawelaFocusPlannedTourOverlay = function(tourId) {
                           const parsed = Number(tourId);
                           if (!Number.isFinite(parsed) || parsed <= 0) return;

                           const overlays = Array.isArray(window.__gawelaLastPlannedTourOverlays)
                             ? window.__gawelaLastPlannedTourOverlays
                             : [];
                           const overlay = overlays.find(item => Number(item && item.id) === parsed);
                           if (!overlay) return;

                           const coordinates = [];
                           (Array.isArray(overlay.path) ? overlay.path : []).forEach(point => {
                             const coordinate = toMapCoordinate(point);
                             if (Array.isArray(coordinate)) coordinates.push(coordinate);
                           });
                           (Array.isArray(overlay.manualStops) ? overlay.manualStops : []).forEach(point => {
                             const coordinate = toMapCoordinate(point);
                             if (Array.isArray(coordinate)) coordinates.push(coordinate);
                           });
                           if (coordinates.length === 0) return;

                           if (coordinates.length === 1) {
                             map.easeTo({ center: coordinates[0], zoom: Math.max(map.getZoom(), 14), duration: 420 });
                             return;
                           }

                           const bounds = new ttSdk.LngLatBounds();
                           coordinates.forEach(coordinate => bounds.extend(coordinate));
                           map.fitBounds(bounds, { padding: 64, maxZoom: 15, duration: 420 });
                         };
                         const scalePopupElement = function() {};

                         window.gawelaSetAllMarkerPopupsVisible = function(visible) {
                           if (visible && !routePopupVisible) dismissedOrderPopupIds.clear();
                           routePopupVisible = !!visible;
                           mapMarkers.forEach(m => {
                             const p = m.getPopup();
                             if (!p) return;
                             if (m.__gawelaDuplicateOrderPin) { p.remove(); return; }
                             if (dismissedOrderPopupIds.has(String(m.__gawelaOrderId || ''))) { p.remove(); return; }
                             if (routePopupVisible) {
                               if (typeof p.isOpen !== 'function' || !p.isOpen()) p.addTo(map);
                               scalePopupElement(p);
                               enableOrderPopupInteraction(p);
                             }
                             else {
                               const markerId = (m && m.__gawelaOrderId) ? String(m.__gawelaOrderId) : '';
                               if (stickyPopupOrderId && markerId === stickyPopupOrderId) {
                                 if (typeof p.isOpen !== 'function' || !p.isOpen()) p.addTo(map);
                                 scalePopupElement(p);
                                 enableOrderPopupInteraction(p);
                                 bringOrderPopupToFront(p);
                               } else {
                                 p.remove();
                               }
                             }
                           });
                           routeMarkers.forEach(m => {
                             const p = m.getPopup();
                             if (!p) return;
                             if (dismissedOrderPopupIds.has(String(m.__gawelaOrderId || ''))) { p.remove(); return; }
                             if (routePopupVisible) {
                               if (typeof p.isOpen !== 'function' || !p.isOpen()) p.addTo(map);
                               scalePopupElement(p);
                               enableOrderPopupInteraction(p);
                             }
                             else {
                               const markerId = (m && m.__gawelaOrderId) ? String(m.__gawelaOrderId) : '';
                               if (stickyPopupOrderId && markerId === stickyPopupOrderId) {
                                 if (typeof p.isOpen !== 'function' || !p.isOpen()) p.addTo(map);
                                 scalePopupElement(p);
                                 enableOrderPopupInteraction(p);
                                 bringOrderPopupToFront(p);
                               } else {
                                 p.remove();
                               }
                             }
                           });
                         };
                         window.gawelaSetMarkerPopupHoverEnabled = function(enabled) {
                           markerPopupHoverEnabled = !!enabled;
                           if (markerPopupHoverEnabled || routePopupVisible) return;
                           mapMarkers.forEach(closeMarkerPopupAfterHover);
                           routeMarkers.forEach(closeMarkerPopupAfterHover);
                         };
                         window.gawelaSetPopupSizeMultiplier = function(multiplier) {
                           const parsed = Number(multiplier);
                           manualPopupScale = Number.isFinite(parsed) ? Math.max(0.7, Math.min(1.8, parsed)) : 1.0;
                           recomputePopupScale();
                         };
                         window.gawelaSetPopupZoomBehaviorStrength = function(strength) {
                           const parsed = Number(strength);
                           popupZoomBehaviorStrength = Number.isFinite(parsed) ? Math.max(0.2, Math.min(4.0, parsed)) : 1.0;
                           recomputePopupScale();
                         };
                         window.gawelaSetDetailsToggle = function(isVisible, glyph) {
                           if (!detailsToggleEl) return;
                           const visible = !!isVisible;
                           detailsToggleEl.classList.toggle('visible', visible);
                           detailsToggleEl.setAttribute('aria-hidden', visible ? 'false' : 'true');
                           detailsToggleEl.textContent = resolveDetailsToggleGlyph(glyph);
                         };
                         window.gawelaSetSpeedLimit = function(maxSpeedKmh) {
                           const badge = document.getElementById('speedLimitBadge');
                           if (!badge) return;
                           const parsed = Number(maxSpeedKmh);
                           const speed = Number.isFinite(parsed) && parsed > 0 ? Math.round(parsed) : 0;
                           badge.classList.toggle('hidden', speed <= 0);
                           const value = badge.querySelector('span');
                           if (value) value.textContent = speed > 0 ? String(speed) : '';
                         };
                         window.gawelaMapReady = true;
                       } catch (err) {
                         const msg = err && err.message ? err.message : 'Unbekannter Initialisierungsfehler';
                         setStatus(`Karteninitialisierung fehlgeschlagen: ${msg}`, true);
                         postDiag(false, `Karteninitialisierung fehlgeschlagen: ${msg}`);
                       }
                     })();
                   }
                 </script>
               </body>
               </html>
               """;

        return template
            .Replace("__TT_KEY__", EscapeJsString((tomTomApiKey ?? string.Empty).Trim()))
            .Replace("__TT_TRAFFIC__", tomTomShowTrafficFlow ? "true" : "false")
            .Replace("__TT_OVERLAY_STYLE__", EscapeJsString(string.IsNullOrWhiteSpace(mapOverlayStyle) ? "standard" : mapOverlayStyle.Trim()))
            .Replace("__TT_TRAFFIC_INCIDENTS__", mapOverlayShowTrafficIncidents ? "true" : "false")
            .Replace("__TT_ROAD_LABELS__", mapOverlayShowRoadLabels ? "true" : "false")
            .Replace("__TT_POI__", mapOverlayShowPoi ? "true" : "false")
            .Replace("__TT_USE_VEHICLE_DIMENSIONS__", mapOverlayUseVehicleDimensions ? "true" : "false")
            .Replace("__TT_USE_VEHICLE_WEIGHT_RESTRICTIONS__", mapOverlayUseVehicleWeightRestrictions ? "true" : "false")
            .Replace("__TT_USE_DEPART_AT_TRAFFIC__", mapOverlayUseDepartAtTraffic ? "true" : "false")
            .Replace("__INITIAL_MAP_VIEWPORT__", System.Text.Json.JsonSerializer.Serialize(viewport))
            .Replace("__TT_AVOID_FERRIES__", mapOverlayAvoidFerries ? "true" : "false")
            .Replace("__PIN_INFO_CARD_SCALE__", pinInfoCardScaleToken)
            .Replace("__TT_TILE_CACHE__", tomTomEnableTileCache ? "true" : "false")
            .Replace("__CURRENT_ROUTE_MAX_SPEED__", currentRouteAppliedMaxSpeedKmh > 0 ? currentRouteAppliedMaxSpeedKmh.ToString(System.Globalization.CultureInfo.InvariantCulture) : string.Empty)
            .Replace("__SPEED_LIMIT_BADGE_HIDDEN__", currentRouteAppliedMaxSpeedKmh > 0 ? string.Empty : "hidden")
            .Replace("__MAP_OPTIONS_BUTTON_CONTENT__", mapOptionsButtonContent)
            .Replace("__FLEET_TRACKS_BUTTON_CONTENT__", fleetTracksButtonContent)
            .Replace("__INFO_ICON_LOCATION__", infoIconLocation)
            .Replace("__INFO_ICON_PRODUCTS__", infoIconProducts)
            .Replace("__INFO_ICON_WEIGHT__", infoIconWeight);
    }

    private static string BuildMapOptionsButtonContent()
    {
        try
        {
            var resourceUri = new Uri("pack://application:,,,/Assets/MapOptions.png", UriKind.Absolute);
            var resource = System.Windows.Application.GetResourceStream(resourceUri);
            if (resource?.Stream is null)
            {
                return BuildMapOptionsFallbackIcon();
            }

            using var stream = resource.Stream;
            using var memory = new System.IO.MemoryStream();
            stream.CopyTo(memory);
            var bytes = memory.ToArray();
            if (bytes.Length == 0)
            {
                return BuildMapOptionsFallbackIcon();
            }

            var base64 = Convert.ToBase64String(bytes);
            return $"<img src='data:image/png;base64,{base64}' alt='Map options' />";
        }
        catch
        {
            return BuildMapOptionsFallbackIcon();
        }
    }

    private static string BuildFleetTracksButtonContent()
    {
        try
        {
            var resourceUri = new Uri("pack://application:,,,/Assets/Webfleet-Fahrzeugverlauf.png", UriKind.Absolute);
            var resource = System.Windows.Application.GetResourceStream(resourceUri);
            if (resource?.Stream is null)
            {
                return "&#x1F69A;";
            }

            using var stream = resource.Stream;
            using var memory = new System.IO.MemoryStream();
            stream.CopyTo(memory);
            var bytes = memory.ToArray();
            return bytes.Length == 0
                ? "&#x1F69A;"
                : $"<img src='data:image/png;base64,{Convert.ToBase64String(bytes)}' alt='Fahrzeugverlauf' />";
        }
        catch
        {
            return "&#x1F69A;";
        }
    }

    private static string BuildInfoCardIconDataUri(string fileName, string fallbackSvgMarkup)
    {
        _ = fileName;
        return BuildInlineSvgDataUri(fallbackSvgMarkup);
    }

    private static string BuildInlineSvgDataUri(string svgMarkup)
    {
        var payload = string.IsNullOrWhiteSpace(svgMarkup)
            ? "<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 24 24'><circle cx='12' cy='12' r='10' fill='#cbd5e1'/></svg>"
            : svgMarkup;
        var bytes = System.Text.Encoding.UTF8.GetBytes(payload);
        return $"data:image/svg+xml;base64,{Convert.ToBase64String(bytes)}";
    }

    private static string BuildMapOptionsFallbackIcon()
    {
        return "<svg viewBox='0 0 24 24' aria-hidden='true'><path d='M11 2h2l.36 2.13c.56.14 1.1.36 1.6.66l1.9-1.03 1.41 1.41-1.03 1.9c.3.5.52 1.04.66 1.6L22 11v2l-2.13.36c-.14.56-.36 1.1-.66 1.6l1.03 1.9-1.41 1.41-1.9-1.03c-.5.3-1.04.52-1.6.66L13 22h-2l-.36-2.13c-.56-.14-1.1-.36-1.6-.66l-1.9 1.03-1.41-1.41 1.03-1.9c-.3-.5-.52-1.04-.66-1.6L2 13v-2l2.13-.36c.14-.56.36-1.1.66-1.6l-1.03-1.9 1.41-1.41 1.9 1.03c.5-.3 1.04-.52 1.6-.66L11 2zm1 6a4 4 0 100 8 4 4 0 000-8z'/></svg>";
    }

    private static string EscapeJsString(string value)
    {
        return value
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("'", "\\'", StringComparison.Ordinal);
    }
}
