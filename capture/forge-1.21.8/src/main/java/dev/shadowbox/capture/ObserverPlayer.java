package dev.shadowbox.capture;

import com.mojang.authlib.GameProfile;
import io.netty.channel.ChannelFutureListener;
import net.minecraft.network.protocol.Packet;
import net.minecraft.network.protocol.PacketFlow;
import net.minecraft.server.MinecraftServer;
import net.minecraft.server.level.ClientInformation;
import net.minecraft.server.level.ServerLevel;
import net.minecraft.server.level.ServerPlayer;
import net.minecraft.server.network.CommonListenerCookie;
import net.minecraft.server.network.ServerGamePacketListenerImpl;

import javax.annotation.Nullable;

/**
 * A player that only stands (hovers) somewhere so the game treats the place as visited: mobs near a player keep
 * moving, and chunks near one get random ticks and spawning. Nobody is connected; packets go nowhere. The recorder
 * leaves the observers out of what it writes; the walker (see {@link #walker}) is written like any entity.
 */
final class ObserverPlayer extends ServerPlayer {
    /** A visible survival player that walks a route, recorded as "minecraft:player"; the others are invisible observers. */
    final boolean walker;

    ObserverPlayer(ServerLevel level, GameProfile profile, boolean walker) {
        super(level.getServer(), level, profile, ClientInformation.createDefault());
        this.walker = walker;
        new Silent(level.getServer(), this, profile);
    }

    /** Nothing to do: an observer never moves, eats, sleeps or takes damage. */
    @Override
    public void tick() { }

    private static final class Silent extends ServerGamePacketListenerImpl {
        Silent(MinecraftServer server, ServerPlayer player, GameProfile profile) {
            super(server, new net.minecraft.network.Connection(PacketFlow.SERVERBOUND), player, CommonListenerCookie.createInitial(profile, false));
        }

        @Override
        public void send(Packet<?> packet) { }

        @Override
        public void send(Packet<?> packet, @Nullable ChannelFutureListener listener) { }

        @Override
        public void tick() { }
    }
}
