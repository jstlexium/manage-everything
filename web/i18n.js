'use strict';
// Anglais : l'interface est écrite en français ; h() passe chaque texte par tr() (core.js).
// Textes fixes : table EN ; textes avec des nombres ou des noms : motifs RULES.
// shortcut: traduction au rendu par correspondance de texte, un texte oublié reste en français ; passer à des clés si l'app grossit.

const EN = {
  // Navigation, commun
  'Boutique': 'Shop', 'Casier': 'Locker', 'Carrière': 'Career', 'En partie': 'Live match', 'Mon compte': 'My account',
  'Chercher': 'Search', 'Joueur introuvable. Écris son Riot ID complet : Pseudo#TAG.': 'Player not found. Type their full Riot ID: Name#TAG.',
  'Joueurs de ta région seulement. Le casier d\'un autre joueur n\'est pas lisible : Riot le refuse (ses skins équipés se voient dans Tracker Live, en partie avec lui).':
    'Players from your region only. Another player\'s collection can\'t be read: Riot refuses it (their equipped skins show in Tracker Live, in a match with them).',
  'Bannières': 'Banners', 'Réglages': 'Settings', 'Compte': 'Account', 'Rétrécir': 'Smaller', 'Agrandir': 'Larger',
  'Réessayer': 'Retry', 'Actualiser': 'Refresh', 'Chargement…': 'Loading…', 'Charger plus': 'Load more',
  'Se déconnecter': 'Sign out', 'Recherche…': 'Searching…', 'Aucune vidéo trouvée': 'No video found',
  'YouTube injoignable': 'YouTube unreachable', '▶ Présentation YouTube': '▶ YouTube showcase',
  '▶ Présentation vidéo': '▶ Video showcase', 'maintenant': 'now', 'Contenu': 'Contents', 'Autres': 'Other', 'Autre': 'Other',
  'Trop de demandes : réessaie dans une minute.': 'Too many requests: try again in a minute.',
  'Riot limite le nombre de demandes : réessaie dans une minute.': 'Riot is rate limiting: try again in a minute.',
  'Ces infos sont privées.': 'This info is private.', 'Connexion Epic refusée.': 'Epic sign-in refused.',
  // Réglages
  'Mes jeux': 'My games', 'Ajouter': 'Add',
  'Touche un jeu pour l\'ajouter ou le retirer des onglets du bas. Tu peux en suivre plusieurs.': 'Tap a game to add it to or remove it from the bottom tabs. You can follow several.',
  'Alertes Discord': 'Discord alerts', '● Activé': '● On', '○ Pas lié': '○ Not linked', 'Être prévenu sur Discord': 'Get alerts on Discord',
  'Ton téléphone te prévient quand un skin Valorant ou Fortnite que tu trackes arrive en boutique. Le bot Discord peut aussi t\'envoyer un MP : suis les 4 étapes.': 'Your phone alerts you when a Valorant or Fortnite skin you track shows up in the shop. The Discord bot can also DM you: follow the 4 steps.',
  '1. Tracke des skins : Boutique Valorant ou Fortnite › « Tracker un skin », puis l\'étoile ★ sur ceux que tu veux.': '1. Track skins: Valorant or Fortnite Shop › "Track a skin", then the ★ star on the ones you want.',
  'Rejoindre le serveur Discord': 'Join the Discord server',
  '2. Rejoins le serveur Discord Track Anything : le bot ne peut t\'écrire qu\'aux membres.': '2. Join the Track Anything Discord server: the bot can only DM members.',
  '3. Copie ton ID Discord (Paramètres Discord › Avancés › Mode développeur, puis appui long sur ton profil › Copier l\'identifiant) et colle-le ici :': '3. Copy your Discord ID (Discord Settings › Advanced › Developer Mode, then long-press your profile › Copy User ID) and paste it here:',
  '4. Le bot t\'envoie un code à 6 chiffres en MP : tape-le et valide.': '4. The bot DMs you a 6-digit code: type it and confirm.',
  'Langue': 'Language', 'Thème': 'Theme', 'Sombre': 'Dark', 'Clair': 'Light', 'Français': 'Français', 'English': 'English',
  'Ambre': 'Amber', 'Noir': 'Black', 'Nuit': 'Night', 'Citron': 'Lime', 'Lavande': 'Lavender', 'Papier': 'Paper',
  'Les noms des skins, cartes et objets suivent aussi la langue choisie.': 'Skin, map and item names follow the chosen language too.',
  // Riot
  'Connecte ton compte Riot pour voir ta boutique, ton casier et ta carrière.': 'Sign in to Riot to see your shop, locker and career.',
  'La connexion se fait sur la page officielle de Riot : l\'app ne voit jamais ton mot de passe.': 'You sign in on Riot\'s official page: the app never sees your password.',
  'Se connecter à Riot': 'Sign in to Riot', 'Compte Riot': 'Riot account',
  // Boutique Valorant
  'Offres du jour': 'Daily offers', 'Packs': 'Bundles', 'Pack': 'Bundle', 'Marché nocturne': 'Night market', 'fin dans': 'ends in',
  'Toucher pour révéler': 'Tap to reveal', 'Le marché nocturne ouvre dans': 'Night market opens in',
  'Skin inconnu': 'Unknown skin', 'Porte-bonheur': 'Gun buddy', 'Carte de joueur': 'Player card', 'Tag': 'Spray',
  'Titre': 'Title', 'Objet': 'Item', 'Flex': 'Flex', 'Base': 'Base', 'Équipé': 'Equipped',
  'effets visuels': 'VFX', 'animation': 'animation', 'finisher': 'finisher', 'sons': 'sounds', 'compteur': 'kill counter',
  'bannière': 'kill banner', 'inspection': 'inspect', 'aléatoire': 'randomizer', 'top frag': 'top frag', 'selon le camp': 'side swap',
  // Casier
  'Équipement': 'Loadout', 'Seulement le skin standard.': 'Only the default skin.', 'Cosmétiques': 'Cosmetics',
  'Cartes de joueur': 'Player cards', 'Tags': 'Sprays', 'Titres': 'Titles', 'Porte-bonheurs': 'Gun buddies',
  'Rien de possédé pour l\'instant.': 'Nothing owned yet.',
  // Carrière
  'Pic': 'Peak', 'Niveau': 'Level', 'Victoires (acte)': 'Wins (act)', 'Parties (acte)': 'Matches (act)', 'Rang par acte': 'Rank by act',
  'Dernières parties': 'Recent matches', 'Non classé': 'Unrated', 'Compétition': 'Competitive', 'Personnalisée': 'Custom',
  'Deathmatch par équipe': 'Team Deathmatch', 'Escalade': 'Escalation', 'Réplication': 'Replication', 'Acte inconnu': 'Unknown act',
  'Maîtrise des agents': 'Agent mastery', 'PC': 'PC', 'Console': 'Console',
  'Statistiques (classé, acte)': 'Stats (ranked, act)', 'Statistiques (classé)': 'Stats (ranked)',
  'Acte actuel': 'Current act', 'Tous les actes': 'All acts (lifetime)', 'Aucune partie classée sur cette période.': 'No ranked matches in this period.',
'Dégâts / manche': 'Damage / round', 'Victoires %': 'Win %', 'V / D': 'W / L',
  'Présentation': 'Showcase',
  'Mise à jour disponible': 'Update available', 'Mise à jour': 'Update', 'Mettre à jour': 'Update', 'Téléchargement…': 'Downloading…',
  'Confirme l\'installation': 'Confirm the install',
  'Application': 'App', 'Rechercher une mise à jour': 'Check for updates', 'Tu as déjà la dernière version.': 'You already have the latest version.',
  'Version de développement : pas de mise à jour.': 'Development build: no updates.',
  'Autorise « Track Anything » à installer des applications, puis appuie à nouveau sur Mettre à jour.': 'Allow "Track Anything" to install apps, then tap Update again.',
  'Aucune partie sur console pour ce compte.': 'No console matches on this account.',
  'Riot limite le nombre de demandes : le reste de l\'historique sera lu au prochain ↻.': 'Riot is rate limiting: the rest of the history loads on the next ↻.',
  // Partie en cours
  'Tu n\'es ni en sélection d\'agents ni en partie.': 'You are not in agent select or in a match.',
  'Ton équipe': 'Your team', 'Adversaires': 'Enemies', 'Joueur caché': 'Hidden player', 'Carte': 'Map',
  // Détail de partie
  'Victoire': 'Victory', 'Défaite': 'Defeat', 'Égalité': 'Draw', 'Attaque': 'Attack', 'Défense': 'Defense', 'Déroulé': 'Timeline',
  'Analyse': 'Analysis', 'Point fort': 'Strength', 'À travailler': 'To work on', 'Attaque / Défense': 'Attack / Defense',
  'Kills par arme': 'Kills by weapon', 'Manche par manche': 'Round by round', 'Performance': 'Performance', 'Tracker Score': 'Tracker Score',
  'sur 10': 'out of 10', 'Duels': 'Duels', 'Clutchs': 'Clutches', 'Survie': 'Survival', '1ers kills / morts': 'First kills / deaths',
  'Dégâts ±': 'Damage ±', 'Achat complet': 'Full buy', 'Semi-achat': 'Half buy', 'Semi-éco': 'Half eco', 'Éco': 'Eco', 'Pistolet': 'Pistol',
  'Spike posé': 'Spike planted', 'Spike désamorcé': 'Spike defused', 'Spike explosé': 'Spike detonated', 'Temps écoulé': 'Time ran out',
  'Élimination': 'Elimination', 'Désamorçage': 'Defuse', 'Abandon': 'Surrender', 'Capacité': 'Ability', 'Ultime': 'Ultimate',
  'Couteau': 'Knife', 'Premier kill': 'First kill', 'Première mort': 'First death', 'Dominé': 'Dominated', 'Dominé par lui': 'Dominated by them',
  'tué par': 'killed by', 'Mort': 'Death', 'Exceptionnel': 'Outstanding', 'Très bon': 'Very good', 'Bon': 'Good', 'Moyen': 'Average',
  'Économie de l\'équipe': 'Team economy', 'Manches gagnées selon l\'achat de ton équipe.': 'Rounds won by your team\'s buy.',
  'ACS le plus bas de ton équipe : cherche plus de dégâts et d\'impact par manche.': 'Lowest ACS on your team: look for more damage and impact per round.',
  'Difficile': 'Tough', 'Chute': 'Fall', 'équipe': 'team', 'Ce compte ne figure pas dans cette partie.': 'This account is not in this match.',
  'Manche gagnée': 'Round won', 'Manche perdue': 'Round lost', 'Chiffre : tes kills': 'Number: your kills', 'Prolongations': 'Overtime',
  // Fortnite
  'Piste musicale': 'Music track', 'Nouvelle boutique dans': 'New shop in', 'Compte Epic Games': 'Epic Games account',
  'Connecte ton compte Epic Games pour voir tes V-Bucks, tes stats et tes rangs.': 'Sign in to Epic Games to see your V-Bucks, stats and ranks.',
  'La connexion se fait sur la page officielle d\'Epic : l\'app ne voit jamais ton mot de passe.': 'You sign in on Epic\'s official page: the app never sees your password.',
  'Se connecter à Epic Games': 'Sign in to Epic Games', 'Classé': 'Ranked', 'Stats Battle Royale': 'Battle Royale stats',
  'depuis toujours': 'lifetime', 'Aucune partie trouvée.': 'No matches found.', 'Parties': 'Matches', 'Victoires': 'Wins',
  '% victoire': 'Win %', 'Éliminations': 'Eliminations', 'Heures': 'Hours', 'Toutes': 'All', 'Section': 'Squad',
  'Moi': 'Me', "Pseudo d'un autre joueur": "Another player's name", 'Aucun compte Epic avec ce pseudo.': 'No Epic account with this name.', 'Autre joueur': 'Other player',
  'Rang par file': 'Rank by queue', 'Par mode': 'By mode', 'Aucune partie classée': 'No ranked matches', 'Statistiques': 'Stats', 'Élim. / partie': 'Elims / match',
  'Modes temporaires': 'Limited modes', 'Zéro construction': 'Zero Build', 'Reload zéro construction': 'Reload Zero Build',
  'OG zéro construction': 'OG Zero Build', 'Boxfights (Arène 1v1 / 2v2)': 'Boxfights (Arena 1v1 / 2v2)',
  'Argent': 'Silver', 'Or': 'Gold', 'Platine': 'Platinum', 'Diamant': 'Diamond', 'Élite': 'Elite',
  // Gacha
  'En cours': 'Current', 'À venir': 'Upcoming', 'Aucune bannière trouvée.': 'No banner found.', 'Personnage': 'Character', 'Arme': 'Weapon',
  'Fin de la version dans': 'Version ends in', 'commence dans': 'starts in',
  'Pas encore annoncées : elles apparaissent ici dès que Kuro Games les dévoile.': 'Not announced yet: they show up here as soon as Kuro Games reveals them.',
  'Pas encore annoncées : elles apparaissent ici dès que HoYoverse les dévoile.': 'Not announced yet: they show up here as soon as HoYoverse reveals them.',
  // Casier : équiper, catalogue, favoris ; boutique ; partie en cours ; réglages (connexions)
  'Possédé': 'Owned', 'Non possédé': 'Not owned', 'Impossible d\'équiper : ': 'Could not equip: ',
  '★ Favori': '★ Favorite', '☆ Ajouter aux favoris': '☆ Add to favorites', 'Enregistrement…': 'Saving…',
  'Équiper': 'Equip', 'Tous': 'All', 'Possédés': 'Owned', 'Favoris': 'Favorites',
  'Skin favori :': 'Favorite skin:', 'Un de tes favoris est en boutique': 'One of your favorites is in your shop',
  'Tracker un skin': 'Track a skin', 'Rechercher un cosmétique': 'Search a cosmetic', 'Aucun cosmétique trouvé.': 'No cosmetic found.',
  'Recherche impossible : ': 'Search failed: ', 'Aucun favori : cherche un skin, puis touche l\'étoile.': 'No favorites: search a skin, then tap the star.',
  'Tes favoris (signalés quand ils reviennent dans la boutique) :': 'Your favorites (flagged when they come back to the shop):',
  'Ton ID Discord': 'Your Discord ID', 'Code': 'Code', 'Recevoir le code': 'Get the code', 'Valider': 'Confirm', 'Délier': 'Unlink',
  'Code envoyé en MP par le bot Track Anything : tape-le ci-dessous.': 'Code sent by DM from the Track Anything bot: type it below.',
  'Ton téléphone te prévient quand un favori Valorant arrive en boutique. En plus, le bot Discord peut t\'envoyer un MP : il faut être sur le serveur Discord Track Anything. ID : Discord → Paramètres → Avancés → Mode développeur, puis appui long sur ton profil → Copier l\'identifiant.': 'Your phone alerts you when a Valorant favorite shows up in your shop. The Discord bot can also DM you: you must be on the Track Anything Discord server. ID: Discord → Settings → Advanced → Developer Mode, then long-press your profile → Copy User ID.',
  'Rechercher un skin': 'Search a skin', 'Aucun skin trouvé.': 'No skin found.', 'Tous les skins': 'All skins',
  '🔍 Tous les skins': '🔍 All skins', '← Retour': '← Back', 'Vide': 'Empty',
  'Choisis l\'emplacement à remplacer :': 'Pick the slot to replace:', 'Touche un objet pour l\'équiper.': 'Tap an item to equip it.',
  'Riot ne renvoie pas ton équipement : réessaie dans un instant.': 'Riot did not return your loadout: try again in a moment.',
  'Aucune partie de ce type dans l\'historique chargé.': 'No match of this kind in the loaded history.',
  'Que des skins standard.': 'Only default skins.', 'Choix en cours': 'Picking', 'pas verrouillé': 'not locked',
  '5 dernières': 'Last 5', 'Touche un joueur pour voir ses skins, son nom pour ouvrir son tracker. K/D, ACS et HS % : ses 20 dernières parties compétitives de l\'acte.':'Tap a player to see their skins, their name to open their tracker. K/D, ACS and HS %: their last 20 competitive matches this act.',
  'TON DUO': 'YOUR DUO', 'TON TRIO': 'YOUR TRIO', 'TON GROUPE DE 4': 'YOUR 4-STACK', 'TON GROUPE DE 5': 'YOUR 5-STACK', 'GROUPE DE 4': '4-STACK', 'GROUPE DE 5': '5-STACK',
  '{0}/{1} parties': '{0}/{1} matches',
  'Connexions': 'Connections', 'Non connecté': 'Not signed in', 'Se connecter': 'Sign in', 'Connecté': 'Signed in',
  'Utiliser': 'Use', 'Retirer': 'Remove', 'Compte ouvert': 'Active account', 'Session expirée': 'Session expired',
  'Se reconnecter': 'Sign in again', 'Ajouter un compte': 'Add an account', 'Ajouter un compte Riot': 'Add a Riot account',
  'Ajouter un compte Epic': 'Add an Epic account', 'Comptes Epic Games': 'Epic Games accounts',
  'Les connexions se font sur les pages officielles : l\'app ne voit jamais tes mots de passe.': 'You sign in on the official pages: the app never sees your passwords.',
};

// [motif français, remplacement anglais] ; essayés dans l'ordre quand la table n'a pas le texte.
const RULES = [
  [/^Équiper · (.*)$/, (m, c) => `Equip · ${tr(c)}`], [/^★ Favoris \((\d+)\)$/, '★ Favorites ($1)'],
  [/^★ Tracker un skin \((\d+)\)$/, '★ Track a skin ($1)'], [/^(\d+) résultats?$/, (m, n) => `${n} result${n === '1' ? '' : 's'}`],
  [/^(.+) \(pas verrouillé\)$/, '$1 (not locked)'], [/^(.+) · niv\. (\d+)$/, (m, r, n) => `${tr(r)} · lvl ${n}`],
  [/^(.*) · (en partie|sélection d'agents) · console$/, (m, q, st) => `${tr(q)} · ${st === 'en partie' ? 'in match' : 'agent select'} · console`],
  [/^(\d+) j (\d+) h (\d+) min$/, '$1 d $2 h $3 min'],
  [/^Niveau (\d+)( · )?(.*)$/, (m, n, sep, rest) => `Level ${n}${sep ? ' · ' + tr(rest) : ''}`],
  [/^Sur (\d+) parties classées de l'acte lues par l'app\.$/, 'From $1 ranked matches of the act read by the app.'],
  [/^K\/D, HS, dégâts, ACS : sur (\d+) parties classées lues par l'app\.$/, 'K/D, HS, damage, ACS: from $1 ranked matches read by the app.'],
  [/^Acte actuel · (.*)$/, 'Current act · $1'],
  [/^Version installée : (.*)$/, 'Installed version: $1'],
  [/^Rang (\d+)$/, 'Rank $1'], [/^niv\. (\d+)$/, 'lvl $1'], [/^Maîtrise (\d+)$/, 'Mastery $1'],
  [/^(\d+) skins possédés$/, '$1 skins owned'], [/^(\d+) possédés?$/, '$1 owned'], [/^(\d+)\/(\d+) variantes$/, '$1/$2 variants'],
  [/^(\d+) V · (\d+) parties$/, '$1 W · $2 matches'], [/^(\d+) kills?$/, (m, n) => `${n} kill${n > 1 ? 's' : ''}`],
  [/^([\d\s.,]+) parties$/, '$1 matches'],
  [/^(.*) · en partie$/, (m, q) => `${tr(q)} · in match`], [/^(.*) · sélection d'agents$/, (m, q) => `${tr(q)} · agent select`],
  [/^(\d+) % · meilleur : (.*)$/, (m, p, d) => `${p} % · best: ${tr(d)}`],
  [/^(Bronze|Argent|Or|Platine|Diamant) (\d)$/, (m, t, n) => `${tr(t)} ${n}`],
  [/^Version (.+) (installée : (.+))$/, 'Version $1 (installed: $2)'],
  [/^Nouveautés de la version (.+)$/, "What's new in version $1"],
  [/^Version (.*)$/, 'Version $1'], [/^Source : wiki (.*) \(Fandom\), heures du serveur Europe\.$/, 'Source: $1 wiki (Fandom), Europe server times.'],
  [/^(Personnage|Arme|Agent|W-Engine) ·$/, (m, k) => `${tr(k)} ·`], [/^(5★|4★|S|A) · (.*)$/, (m, r, k) => `${r} · ${tr(k)}`],
  [/^(.*) · (\d+ \w+\.?)$/, (m, q, d) => `${tr(q)} · ${d}`],
  [/^(.+) · début en (attaque|défense)$/, (m, q, s) => `${q} · started on ${s === 'attaque' ? 'attack' : 'defense'}`],
  [/^(.+) · ACS (\d+) · ADR (\d+)$/, (m, t, a, d) => `${tr(t)} · ACS ${a} · ADR ${d}`],
  [/^Manche (\d+)$/, 'Round $1'], [/^· début en (attaque|défense)$/, (m, s) => `· started on ${s === 'attaque' ? 'attack' : 'defense'}`],
  [/^(Attaque|Défense) ·$/, (m, s) => `${tr(s)} ·`], [/^(Victoire|Défaite|Égalité) (\d+-\d+)$/, (m, r, s) => `${tr(r)} ${s}`],
  [/^(\d+) Clutch( perdu)?$/, (m, n, lost) => `${n} clutch${lost ? ' lost' : ''}`],
  [/^n° (\d+) \/ (\d+)$/, '#$1 / $2'], [/^TS (.*) · n° (\d+)$/, 'TS $1 · #$2'],
  [/^Accès refusé \(code (\d+)\)\. Reconnecte-toi puis réessaie\.$/, 'Access denied (code $1). Sign in again and retry.'],
  [/^Le serveur a répondu (\d+)\.$/, 'The server answered $1.'], [/^Epic a répondu (\d+)\.$/, 'Epic answered $1.'],
  [/^Région : (.*)$/, 'Region: $1'],
  // Analyse de partie
  [/^Arme principale : (.*) \((\d+) kills\)\.$/, 'Main weapon: $1 ($2 kills).'],
  [/^Bonne visée : (.*) de tirs à la tête\.$/, 'Good aim: $1 headshots.'],
  [/^Seulement (.*) de tirs à la tête : garde le viseur à hauteur de tête\.$/, 'Only $1 headshots: keep your crosshair at head level.'],
  [/^Clutchs : (\d+) gagnés sur (\d+)\.$/, 'Clutches: $1 won out of $2.'],
  [/^Duels d'ouverture : (\d+) gagnés, (\d+) perdus\.$/, 'Opening duels: $1 won, $2 lost.'],
  [/^Dégâts : (\d+) infligés pour (\d+) reçus\.$/, 'Damage: $1 dealt, $2 taken.'],
  [/^KAST (.*) : impact \(kill, assist, survie ou mort échangée\) dans (\d+) manches sur (\d+)\.$/, 'KAST $1: impact (kill, assist, survived or traded) in $2 of $3 rounds.'],
  [/^Manches pistolet : (.*) gagnées\.$/, 'Pistol rounds: $1 won.'],
  [/^Meilleur ACS de ton équipe \((\d+)\)\.$/, 'Best ACS on your team ($1).'],
  [/^Meilleure manche : n° (\d+), (\d+) kills et (\d+) dégâts\.$/, 'Best round: #$1, $2 kills and $3 damage.'],
  [/^Survie : (.*) des manches\.$/, 'Survival: $1 of rounds.'],
  [/^Tracker Score (.*) : classé n° (\d+) sur les (\d+) joueurs de la partie\.$/, 'Tracker Score $1: ranked #$2 of the $3 players in the match.'],
  [/^Tu meurs en premier dans (\d+) manches : évite de prendre le premier duel sans soutien\.$/, 'You die first in $1 rounds: avoid taking the first duel without support.'],
  [/^Côté à travailler : (.*) \((.*) de manches gagnées contre (.*)\)\.$/, (m, s, a, b) => `Side to work on: ${tr(s[0].toUpperCase() + s.slice(1)).toLowerCase()} (${a} of rounds won vs ${b}).`],
  [/^(\d+) manches gagnées en éco\.$/, '$1 rounds won on eco.'],
  [/^(\d+) manches perdues après ta mort en ouverture\.$/, '$1 rounds lost after you died first.'],
  [/^(\d+) manches à 3 kills ou plus, dont (\d+) ACE\.$/, '$1 rounds with 3+ kills, including $2 ACE.'],
  [/^(\d+) manches à 3 kills ou plus\.$/, '$1 rounds with 3+ kills.'],
  [/^(Attaque|Défense) : (\d+)\/(\d+) manches gagnées, K\/D (.*), (\d+) dégâts par manche\.$/, (m, s, w, c, kd, d) => `${tr(s)}: ${w}/${c} rounds won, K/D ${kd}, ${d} damage per round.`],
];

function tr(text) {
  if (PREFS.lang !== 'en' || !text) return text;
  const core = text.trim();
  if (!core) return text;
  let out = EN[core];
  if (out == null) {
    for (const [re, to] of RULES) {
      if (re.test(core)) { out = core.replace(re, to); break; }
    }
  }
  if (out == null) return text;
  const lead = text.match(/^\s*/)[0], trail = text.match(/\s*$/)[0];
  return lead + out + trail;
}
