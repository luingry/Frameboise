//! From lines scattered over a picture to text in the order a person reads it: columns one after the other, the cells of
//! a table side by side with a tab between them, a blank line where the picture leaves room.

#[derive(Debug, Clone)]
pub struct Line {
    pub text: String,
    pub left: f32,
    pub top: f32,
    pub right: f32,
    pub bottom: f32,
}

impl Line {
    fn height(&self) -> f32 {
        self.bottom - self.top
    }

    /// How much of the lower one is at the height of the other, from 0 to 1.
    fn shared(&self, other: &Line) -> f32 {
        let shared = self.bottom.min(other.bottom) - self.top.max(other.top);
        shared / self.height().min(other.height()).max(1.0)
    }

    fn beside(&self, other: &Line) -> bool {
        self.shared(other) > 0.5
    }
}

/// Room between columns, in line heights.
const GUTTER: f32 = 1.2;
/// Room between two pieces of the same row from which they are cells and not words.
const CELL: f32 = 1.8;
/// Room above a row that starts a new block.
const BLOCK: f32 = 1.1;
/// Lines this long, in line heights, are running text and not cells.
const RUNNING: f32 = 14.0;

pub fn compose(lines: Vec<Line>) -> String {
    let mut out = String::new();
    write(lines, &mut out);
    out.trim_end().to_string()
}

pub fn without_inner_spaces(text: &str) -> String {
    let letters: Vec<char> = text.chars().collect();
    let wide = |c: Option<&char>| c.is_some_and(|&c| c >= '\u{2E80}');
    letters
        .iter()
        .enumerate()
        .filter(|&(i, &c)| !(c == ' ' && i > 0 && wide(letters.get(i - 1)) && wide(letters.get(i + 1))))
        .map(|(_, &c)| c)
        .collect()
}

fn write(mut lines: Vec<Line>, out: &mut String) {
    if lines.is_empty() {
        return;
    }
    let height = median(lines.iter().map(Line::height));
    if let Some((left, right)) = columns(&mut lines, height) {
        write(left, out);
        blank(out);
        write(right, out);
        return;
    }
    let blocks = blocks(&mut lines, height);
    if blocks.len() == 1 {
        return write_rows(lines, height, out);
    }
    // The entries of a list are far from each other too, but evenly: they need no blank line.
    let gap = |i: usize| blocks[i][0].top - bottom(&blocks[i - 1]);
    let least = (1..blocks.len()).map(gap).fold(f32::MAX, f32::min);
    let mut single = false;
    for (i, block) in blocks.iter().enumerate() {
        let alone = single;
        single = block.iter().all(|l| block.iter().all(|other| l.beside(other)));
        if i > 0 && !(alone && single && gap(i) < 1.3 * least) {
            blank(out);
        }
        write(block.clone(), out);
    }
}

fn write_rows(lines: Vec<Line>, height: f32, out: &mut String) {
    for row in rows(lines) {
        let mut end = None;
        for piece in row {
            if let Some(end) = end {
                out.push(if piece.left - end > CELL * height { '\t' } else { ' ' });
            }
            out.push_str(piece.text.trim());
            end = Some(piece.right);
        }
        out.push('\n');
    }
}

fn blank(out: &mut String) {
    if !out.is_empty() && !out.ends_with("\n\n") {
        out.push('\n');
    }
}

fn bottom(lines: &[Line]) -> f32 {
    lines.iter().fold(f32::MIN, |b, l| b.max(l.bottom))
}

/// Cuts at the widest strip that no line crosses, unless what it separates are the cells of a table.
fn columns(lines: &mut Vec<Line>, height: f32) -> Option<(Vec<Line>, Vec<Line>)> {
    lines.sort_by(|a, b| a.left.total_cmp(&b.left));
    let cut = widest_gap(lines, GUTTER * height, |l| (l.left, l.right))?;
    let (left, right) = (lines[..cut].to_vec(), lines[cut..].to_vec());
    let running = |side: &[Line]| side.len() >= 3 && median(side.iter().map(|l| l.right - l.left)) > RUNNING * height;
    if !(running(&left) && running(&right)) && is_table(&left, &right, lines, height) {
        return None;
    }
    Some((left, right))
}

/// Whether what is on one side belongs to what is next to it on the other.
fn is_table(left: &[Line], right: &[Line], lines: &mut Vec<Line>, height: f32) -> bool {
    let (left_rows, right_rows) = (rows(left.to_vec()).len(), rows(right.to_vec()).len());
    let few_on_left = left_rows < right_rows;
    let (few, many) = if few_on_left { (left, right) } else { (right, left) };
    // Row by row. A menu next to a full page has far fewer lines than it.
    let aligned = few.iter().filter(|a| many.iter().any(|b| a.beside(b))).count();
    if aligned * 4 >= few.len() * 3 && (left_rows.min(right_rows) == 1 || left_rows.max(right_rows) <= 4 * left_rows.min(right_rows)) {
        return true;
    }
    // Entry by entry, such as a price next to a name and an address: the empty strips across both sides leave one row of
    // the smaller side next to a few lines of the other.
    let edge = right.iter().fold(f32::MAX, |x, l| x.min(l.left));
    let mut parts = 0;
    let mut both = 0;
    let regular = blocks(lines, height).iter().all(|part| {
        let (small, large): (Vec<&Line>, Vec<&Line>) = part.iter().partition(|l| (l.left < edge) == few_on_left);
        parts += !small.is_empty() as usize;
        both += (!small.is_empty() && !large.is_empty()) as usize;
        small.is_empty() || (small.iter().all(|a| small[0].beside(a)) && large.len() <= 4)
    });
    regular && both * 4 >= parts * 3
}

/// Cuts at every strip across the picture that is empty and high enough. Sorts the lines from the top.
fn blocks(lines: &mut Vec<Line>, height: f32) -> Vec<Vec<Line>> {
    lines.sort_by(|a, b| a.top.total_cmp(&b.top));
    let mut all: Vec<Vec<Line>> = Vec::new();
    let mut end = f32::MIN;
    for line in lines.iter() {
        if all.is_empty() || line.top - end > BLOCK * height {
            all.push(Vec::new());
        }
        end = end.max(line.bottom);
        if let Some(block) = all.last_mut() {
            block.push(line.clone());
        }
    }
    all
}

/// Where the widest gap larger than `least` is: the index of the first line after it. The lines are sorted by start.
fn widest_gap(lines: &[Line], least: f32, span: impl Fn(&Line) -> (f32, f32)) -> Option<usize> {
    let mut end = f32::MIN;
    let mut best = (least, None);
    for (i, line) in lines.iter().enumerate() {
        let (from, to) = span(line);
        if i > 0 && from - end > best.0 {
            best = (from - end, Some(i));
        }
        end = end.max(to);
    }
    best.1
}

fn rows(mut lines: Vec<Line>) -> Vec<Vec<Line>> {
    lines.sort_by(|a, b| a.top.total_cmp(&b.top));
    let mut rows: Vec<Vec<Line>> = Vec::new();
    for line in lines {
        let fit = |row: &Vec<Line>| row.iter().map(|other| other.shared(&line)).fold(f32::MAX, f32::min);
        match rows.iter_mut().max_by(|a, b| fit(a).total_cmp(&fit(b))).filter(|row| fit(row) > 0.3) {
            Some(row) => row.push(line),
            None => rows.push(vec![line]),
        }
    }
    for row in &mut rows {
        row.sort_by(|a, b| a.left.total_cmp(&b.left));
    }
    rows
}

fn median(values: impl Iterator<Item = f32>) -> f32 {
    let mut all: Vec<f32> = values.collect();
    all.sort_by(f32::total_cmp);
    all[all.len() / 2]
}

#[cfg(test)]
mod tests {
    use super::*;

    fn at(left: f32, top: f32, text: &str) -> Line {
        Line { text: text.into(), left, top, right: left + 7.0 * text.chars().count() as f32, bottom: top + 14.0 }
    }

    #[test]
    fn nothing_is_nothing() {
        assert_eq!(compose(Vec::new()), "");
    }

    #[test]
    fn a_paragraph_keeps_its_lines_and_a_gap_is_a_blank_line() {
        let text = compose(vec![at(10.0, 80.0, "Next one."), at(10.0, 10.0, "First line"), at(10.0, 32.0, "second line.")]);
        assert_eq!(text, "First line\nsecond line.\n\nNext one.");
    }

    #[test]
    fn cells_of_a_table_share_a_row() {
        let mut lines = Vec::new();
        for (i, (name, price)) in [("Ana Prado", "$ 182"), ("Jonas Weber", "$ 96"), ("Mei Tanaka", "$ 240")].iter().enumerate() {
            lines.push(at(300.0, 11.0 + 22.0 * i as f32, price));
            lines.push(at(10.0, 10.0 + 22.0 * i as f32, name));
        }
        assert_eq!(compose(lines), "Ana Prado\t$ 182\nJonas Weber\t$ 96\nMei Tanaka\t$ 240");
    }

    #[test]
    fn columns_of_running_text_follow_each_other() {
        let long = "a line of an article that goes on";
        let mut lines = vec![at(10.0, 0.0, "The title goes over both of the columns, from one side of the page to the other")];
        for i in 0..4 {
            lines.push(at(10.0, 60.0 + 20.0 * i as f32, &format!("{long} L{i}")));
            lines.push(at(320.0, 60.0 + 20.0 * i as f32, &format!("{long} R{i}")));
        }
        let text = compose(lines);
        let order: Vec<&str> = text.lines().filter(|l| l.starts_with(long)).map(|l| &l[long.len() + 1..]).collect();
        assert_eq!(order, ["L0", "L1", "L2", "L3", "R0", "R1", "R2", "R3"]);
        assert!(text.starts_with("The title"));
    }

    #[test]
    fn a_menu_beside_a_page_comes_first() {
        let mut lines: Vec<Line> = (0..5).map(|i| at(10.0, 100.0 + 46.0 * i as f32, &format!("Menu {i}"))).collect();
        lines.extend((0..9).map(|i| at(250.0, 20.0 + 20.0 * i as f32, "A longer line of the page itself, next to it")));
        let text = compose(lines);
        assert!(text.find("Menu 4").unwrap() < text.find("A longer").unwrap());
    }

    #[test]
    fn an_entry_of_two_rows_keeps_its_price() {
        let mut lines = Vec::new();
        for i in 0..4 {
            let top = 74.0 * i as f32;
            lines.push(at(10.0, top, &format!("Name {i}")));
            lines.push(at(10.0, top + 17.0, &format!("name{i}@example.com")));
            lines.push(at(400.0, top + 9.0, &format!("$ {i}")));
        }
        assert!(compose(lines).starts_with("Name 0\t$ 0\nname0@example.com\n\nName 1\t"));
    }

    #[test]
    fn an_evenly_spaced_list_has_no_blank_lines() {
        let lines = (0..4).map(|i| at(10.0, 46.0 * i as f32, &format!("Item {i}"))).collect();
        assert_eq!(compose(lines), "Item 0\nItem 1\nItem 2\nItem 3");
    }

    #[test]
    fn pieces_of_one_line_get_a_space() {
        assert_eq!(compose(vec![at(10.0, 10.0, "Total:"), at(60.0, 11.0, "$ 12")]), "Total: $ 12");
    }

    #[test]
    fn asian_text_loses_the_added_spaces() {
        assert_eq!(without_inner_spaces("日 本 語 Windows 11"), "日本語 Windows 11");
    }
}
