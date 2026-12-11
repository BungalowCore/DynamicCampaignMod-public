use strict;
use warnings;
use JSON::PP;

# prices.pl <pointvalues.csv> <repo root> [--write]
# Every campaign's "values" by the 0.23.1 rule from the game's point values:
#   the row with an empty loadout, else the Default row (aircraft: Combined) of the campaign's year (latest @YYYY <= year, the unit's
#   own nation's first, for the prefixes in %nationOf only: add a navy there before trusting a nation row of its units; else @start;
#   else undated); a class the campaign names a loadout for ("loadouts") in that loadout's row; a landing ship + 100 a battalion it
#   lifts (ground.lift). Kept as they are: the carrier ladder (by the unit id's pattern, below), %keep (T2, Kilauea, Sacramento,
#   Pegasus, KC-10, the two Soviet oilers), and any unit with no row or a row of 0. Without --write it only lists; with it, it rewrites
#   the "values" object of each campaign.json in place.
my ($csv, $root, $write) = @ARGV;
my %rows;
open(my $in, '<', $csv) or die "$csv: $!";
<$in>;
while (my $line = <$in>) {
    $line =~ s/\r?\n$//;
    my ($folder, $unit, $loadout, $type, $cost) = split /,/, $line;
    $rows{$unit}{$loadout} = { cost => $cost, folder => $folder };
}
close $in;

my %nationOf = (usn => 'US', usaf => 'US', usmc => 'US', usa => 'US', jmsdf => 'Japan', jasdf => 'Japan', jgsdf => 'Japan',
                knm => 'Norway', rnoaf => 'Norway', wp => 'Soviet', ara => 'Argentina', ddr => 'DDR');
my %keep = map { $_ => 1 } qw(usn_ao_t2 usn_ae_kilauea usn_aoe_sacramento usn_phm_pegasus usaf_kc-10 wp_vt_boris_chilikin wp_vt_kazbek rn_ao_leaf);

sub pick {
    my ($unit, $year, $named) = @_;
    my $r = $rows{$unit} or return (undef, 'NO ROW');
    return ($r->{''}{cost}, 'plain') if exists $r->{''};
    my ($prefix) = $unit =~ /^([a-z]+)_/;
    my $nation = $nationOf{$prefix // ''} // '';
    my $base = (values %$r)[0]{folder} eq 'aircraft' ? 'Combined' : ($named // 'Default');
    for my $suffix ($nation ne '' ? ("_$nation", '') : ('')) {
        my @dated = sort { $b <=> $a } grep { $_ <= $year } map { /^\Q$base\E\@(\d{4})\Q$suffix\E$/ ? $1 : () } keys %$r;
        return ($r->{"$base\@$dated[0]$suffix"}{cost}, "$base\@$dated[0]$suffix") if @dated;
    }
    for my $name (($nation ne '' ? ("$base\@start_$nation") : ()), "$base\@start", ($nation ne '' ? ("${base}_$nation") : ()), $base) {
        return ($r->{$name}{cost}, $name) if exists $r->{$name};
    }
    return (undef, 'NO ' . $base . ' ROW: ' . join('|', sort keys %$r));
}

my @campaigns = qw(east_asia_1985 pacific_1985_red_tide atlantic_1972_hold_the_gap atlantic_1972_red_storm_rising black_sea_1985_tutorial);
for my $id (@campaigns) {
    my $path = "$root/mod/dynamic_campaigns/$id/campaign.json";
    open(my $h, '<:raw', $path) or next;
    local $/; my $text = <$h>; close $h;
    my $bom = $text =~ s/^\xEF\xBB\xBF// ? 1 : 0;
    my $def = JSON::PP->new->utf8->decode($text);
    my $values = $def->{values} or do { print "== $id: no values\n"; next; };
    my ($year) = ($def->{start} // '') =~ /^(\d{4})/;
    my $lift = $def->{ground}{lift} // {};
    print "== $id (year $year, " . scalar(keys %$values) . " values)\n";
    my (%new, $moved);
    for my $unit (sort keys %$values) {
        my $old = $values->{$unit};
        my ($cost, $row) = pick($unit, $year, ($def->{loadouts} // {})->{$unit});
        my ($new, $note);
        if ($keep{$unit}) { ($new, $note) = ($old, "KEPT override (game $row " . ($cost // '-') . ")"); }
        elsif ($unit =~ /_cvn?_|_cvh?_|takr_|tavkr|pkr_moskva|_orel|_cvs_/) { ($new, $note) = ($old, "KEPT ladder (game $row " . ($cost // '-') . ")"); }
        elsif (!defined $cost) { ($new, $note) = ($old, "KEPT, $row"); }
        elsif ($cost == 0) { ($new, $note) = ($old, "KEPT, game 0 ($row)"); }
        elsif ($lift->{$unit}) { ($new, $note) = ($cost + 100 * $lift->{$unit}, "$row $cost + 100 x $lift->{$unit}"); }
        else { ($new, $note) = ($cost, $row); }
        $new{$unit} = $new;
        next if $new == $old && $note !~ /KEPT/;
        $moved++ if $new != $old;
        printf "  %-28s %5s -> %5s  %s\n", $unit, $old, $new, $note;
    }
    print "  moved: " . ($moved // 0) . "\n";
    next unless $write;
    # Each "unit": old inside the "values" object only, the file's own layout and line endings kept.
    my ($start) = $text =~ /("values"\s*:\s*\{)/ ? ($-[1]) : die "$id: no values object";
    my $end = index($text, '}', $start);
    my $block = substr($text, $start, $end - $start + 1);
    for my $unit (keys %new) {
        next if $new{$unit} == $values->{$unit};
        my $n = ($block =~ s/("\Q$unit\E"\s*:\s*)\Q$values->{$unit}\E(?=\s*[,}\r\n])/$1$new{$unit}/);
        die "$id: $unit not replaced once" unless $n;
    }
    substr($text, $start, $end - $start + 1) = $block;
    open(my $o, '>:raw', $path) or die;
    print $o ($bom ? "\xEF\xBB\xBF" : '') . $text;
    close $o;
    print "  written\n";
}
