using FishNet.Serializing;
using UnityEngine;
using static AuthorityFishNet.BloodstrikePlayer;

namespace AuthorityFishNet
{
    // FishNet owns the replicate tick, channel and redundancy. This codec is for the payload only.
    //   bit 7: action attached    bits 6..3: axis code    bits 2..0: movement buttons
    //   code 0: no input, 1..9: exact points in {-1,0,1}², 10: analog, 11..14: normalized diagonals
    // Yaw and pitch stay full precision. Clients predict exactly the same input the server reads.
    public static class BloodstrikeInputCodec
    {
        private const int Analog = 10;
        private const int ActionBit = 128;
        private static readonly float Diagonal = new Vector2(1f, 1f).normalized.x;

        private static int AxisCode(Vector2 axis)
        {
            bool digitalX = axis.x == -1f || axis.x == 0f || axis.x == 1f;
            bool digitalY = axis.y == -1f || axis.y == 0f || axis.y == 1f;
            if (Mathf.Abs(axis.x) == Diagonal && Mathf.Abs(axis.y) == Diagonal)
                return 11 + (axis.x > 0 ? 1 : 0) + (axis.y > 0 ? 2 : 0);
            return digitalX && digitalY ? 5 + (int)axis.x + 3 * (int)axis.y : Analog;
        }

        public static void WriteMoveCommand(this Writer writer, MoveCommand command)
        {
            if (!command.HasInput)
            {
                writer.WriteUInt8Unpacked(0);
                return;
            }
            int axis = AxisCode(command.Axis);
            int flags = (command.Buttons & 7) | (axis << 3) | (command.Shot != 0 ? ActionBit : 0);
            writer.WriteUInt8Unpacked((byte)flags);
            writer.WriteInt32(command.Generation);
            writer.WriteSingle(command.Yaw);
            if (axis == Analog)
            {
                writer.WriteSingle(command.Axis.x);
                writer.WriteSingle(command.Axis.y);
            }
            if (command.Shot == 0) return;
            writer.WriteUInt32(command.Shot);
            writer.WriteUInt32(command.ShotWeaponSelection);
            writer.WriteSingle(command.ShotYaw);
            writer.WriteSingle(command.ShotPitch);
            writer.WriteBoolean(command.DemoLiveOnly);
            writer.WriteInt32(command.ShotView.TargetId);
            writer.WriteUInt32(command.ShotView.Earlier);
            writer.WriteUInt32(command.ShotView.Later);
            writer.WriteUInt16(command.ShotView.Blend);
        }

        public static MoveCommand ReadMoveCommand(this Reader reader)
        {
            byte flags = reader.ReadUInt8Unpacked();
            if (flags == 0) return default;
            int axis = (flags >> 3) & 15;
            if (axis == 0 || axis > 14)
                throw new System.IO.InvalidDataException("Unknown Bloodstrike input format.");
            var command = new MoveCommand
            {
                HasInput = true,
                Buttons = (byte)(flags & 7),
                Generation = reader.ReadInt32(),
                Yaw = reader.ReadSingle(),
                Axis = axis > Analog ? new Vector2(((axis - 11) & 1) == 0 ? -Diagonal : Diagonal,
                    ((axis - 11) & 2) == 0 ? -Diagonal : Diagonal) :
                    axis == Analog ? new Vector2(reader.ReadSingle(), reader.ReadSingle()) :
                    new Vector2((axis - 1) % 3 - 1, (axis - 1) / 3 - 1)
            };
            if ((flags & ActionBit) == 0) return command;
            command.Shot = reader.ReadUInt32();
            command.ShotWeaponSelection = reader.ReadUInt32();
            command.ShotYaw = reader.ReadSingle();
            command.ShotPitch = reader.ReadSingle();
            command.DemoLiveOnly = reader.ReadBoolean();
            command.ShotView = new BloodstrikeShotView
            {
                TargetId = reader.ReadInt32(),
                Earlier = reader.ReadUInt32(),
                Later = reader.ReadUInt32(),
                Blend = reader.ReadUInt16()
            };
            return command;
        }
    }
}
