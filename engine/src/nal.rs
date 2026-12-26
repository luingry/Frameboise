//! From the encoder's Annex B stream to what MP4 stores: length-prefixed units and one
//! configuration record with the parameter sets.

use crate::args::Codec;

/// Splits an Annex B stream at its start codes (00 00 01, optionally with one more 00).
pub fn units(data: &[u8]) -> Vec<&[u8]> {
    let mut starts = Vec::new();
    let mut i = 0;
    while i + 3 <= data.len() {
        if data[i + 2] > 1 {
            i += 3;
        } else if data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 1 {
            starts.push(i);
            i += 3;
        } else {
            i += 1;
        }
    }
    let mut out = Vec::with_capacity(starts.len());
    for (n, &start) in starts.iter().enumerate() {
        let mut end = starts.get(n + 1).copied().unwrap_or(data.len());
        // Zeros before the next start code are padding, never part of a unit.
        while end > start + 3 && data[end - 1] == 0 {
            end -= 1;
        }
        if end > start + 3 {
            out.push(&data[start + 3..end]);
        }
    }
    out
}

fn kind(codec: Codec, unit: &[u8]) -> u8 {
    match codec {
        Codec::H264 => unit[0] & 0x1f,
        Codec::Hevc => (unit[0] >> 1) & 0x3f,
    }
}

/// Parameter sets collected from the stream or from the encoder's header.
#[derive(Default, Clone)]
pub struct ParameterSets {
    vps: Vec<u8>,
    sps: Vec<u8>,
    pps: Vec<Vec<u8>>,
}

impl ParameterSets {
    pub fn collect(&mut self, codec: Codec, data: &[u8]) {
        for unit in units(data) {
            match (codec, kind(codec, unit)) {
                (Codec::Hevc, 32) if self.vps.is_empty() => self.vps = unit.to_vec(),
                (Codec::H264, 7) | (Codec::Hevc, 33) if self.sps.is_empty() => self.sps = unit.to_vec(),
                (Codec::H264, 8) | (Codec::Hevc, 34) if !self.pps.iter().any(|p| p == unit) => {
                    self.pps.push(unit.to_vec())
                }
                _ => {}
            }
        }
    }

    pub fn complete(&self, codec: Codec) -> bool {
        self.sps.len() >= 4 && !self.pps.is_empty() && (codec == Codec::H264 || !self.vps.is_empty())
    }

    /// The `avcC` or `hvcC` record.
    pub fn record(&self, codec: Codec) -> Vec<u8> {
        let mut r = Vec::new();
        let put = |r: &mut Vec<u8>, unit: &[u8]| {
            r.extend((unit.len() as u16).to_be_bytes());
            r.extend(unit);
        };
        match codec {
            Codec::H264 => {
                // Version, the three profile bytes of the SPS, 4-byte lengths, 1 SPS.
                r.extend([1, self.sps[1], self.sps[2], self.sps[3], 0xff, 0xe1]);
                put(&mut r, &self.sps);
                r.push(self.pps.len() as u8);
                self.pps.iter().for_each(|p| put(&mut r, p));
                if matches!(self.sps[1], 100 | 110 | 122 | 144) {
                    // 4:2:0, 8 bits, no SPS extension.
                    r.extend([0xfc | 1, 0xf8, 0xf8, 0]);
                }
            }
            Codec::Hevc => {
                // The profile, tier and level follow the 2-byte header and one byte of ids.
                let sps = unescape(&self.sps);
                let mut profile = [0u8; 12];
                if let Some(p) = sps.get(3..15) {
                    profile.copy_from_slice(p);
                }
                r.push(1);
                r.extend(profile);
                // No segmentation hint, no parallelism hint, 4:2:0, 8 bits, unknown
                // rate, one temporal layer, 4-byte lengths, three arrays.
                r.extend([0xf0, 0, 0xfc, 0xfc | 1, 0xf8, 0xf8, 0, 0, 0x0f, 3]);
                for (kind, sets) in
                    [(32u8, std::slice::from_ref(&self.vps)), (33, std::slice::from_ref(&self.sps)), (34, &self.pps[..])]
                {
                    r.push(0x80 | kind);
                    r.extend((sets.len() as u16).to_be_bytes());
                    sets.iter().for_each(|s| put(&mut r, s));
                }
            }
        }
        r
    }
}

/// Removes the emulation prevention bytes (00 00 03).
fn unescape(unit: &[u8]) -> Vec<u8> {
    let mut out = Vec::with_capacity(unit.len());
    let mut zeros = 0;
    for &b in unit {
        if zeros >= 2 && b == 3 {
            zeros = 0;
            continue;
        }
        zeros = if b == 0 { zeros + 1 } else { 0 };
        out.push(b);
    }
    out
}

/// Rewrites a frame with length prefixes. Parameter sets are in the sample entry and
/// delimiters and padding carry nothing, so they stay out.
pub fn to_sample(codec: Codec, data: &[u8]) -> Vec<u8> {
    let mut out = Vec::with_capacity(data.len() + 16);
    for unit in units(data) {
        let skip = match codec {
            Codec::H264 => matches!(kind(codec, unit), 7 | 8 | 9 | 12),
            Codec::Hevc => matches!(kind(codec, unit), 32..=35 | 38),
        };
        if !skip {
            out.extend((unit.len() as u32).to_be_bytes());
            out.extend(unit);
        }
    }
    out
}

/// Whether decoding can start here. Read from the stream, which encoders cannot get
/// wrong, unlike the attribute of the sample.
pub fn is_key(codec: Codec, data: &[u8]) -> bool {
    units(data).iter().any(|u| match codec {
        Codec::H264 => kind(codec, u) == 5,
        Codec::Hevc => (16..=21).contains(&kind(codec, u)),
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn splits_both_kinds_of_start_code() {
        let data = [0, 0, 0, 1, 9, 16, 0, 0, 1, 0x65, 1, 2, 0, 0, 0, 1, 0x41, 7, 0, 0];
        assert_eq!(units(&data), [&[9u8, 16][..], &[0x65, 1, 2], &[0x41, 7]]);
        assert!(units(&[1, 2, 3]).is_empty());
        assert_eq!(to_sample(Codec::H264, &data), [0, 0, 0, 3, 0x65, 1, 2, 0, 0, 0, 2, 0x41, 7]);
        assert!(is_key(Codec::H264, &data));
        assert!(!is_key(Codec::H264, &data[14..]));
    }

    #[test]
    fn avc_record() {
        let mut sets = ParameterSets::default();
        sets.collect(Codec::H264, &[0, 0, 1, 0x67, 100, 0, 40, 0xac, 0, 0, 1, 0x68, 0xee, 1]);
        assert!(sets.complete(Codec::H264));
        assert_eq!(
            sets.record(Codec::H264),
            [1, 100, 0, 40, 0xff, 0xe1, 0, 5, 0x67, 100, 0, 40, 0xac, 1, 0, 3, 0x68, 0xee, 1, 0xfd, 0xf8, 0xf8, 0]
        );
    }

    #[test]
    fn hevc_record_reads_the_escaped_profile() {
        let mut sets = ParameterSets::default();
        // The profile block contains zeros, so the stream carries 00 00 03 inside it.
        let sps = [0x42, 1, 1, 1, 0x60, 0, 0, 3, 0, 0xb0, 0, 0, 3, 0, 0, 3, 0, 0x99, 0xa0];
        for unit in [&[0x40, 1, 5][..], &sps, &[0x44, 1, 9]] {
            sets.collect(Codec::Hevc, &[&[0, 0, 0, 1], unit].concat());
        }
        assert!(sets.complete(Codec::Hevc));
        let r = sets.record(Codec::Hevc);
        assert_eq!(r[..13], [1, 1, 0x60, 0, 0, 0, 0xb0, 0, 0, 0, 0, 0, 0x99]);
        assert_eq!(r[22..27], [3, 0xa0, 0, 1, 0]);
    }
}
